using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 色が少しずつ変わる似た画像 (背景の朝・昼・夜や季節違いなど) を、1 枚の絵をもとに描くセットのビルド (settings.colorMethod = Shift。画面では「カラーシフト」)。
    /// 基準の 1 枚だけを入れ、ほかの絵は「基準の色 × 倍率 + ずれ」の粗い地図 (カラーシフト区画) で描く。
    /// 地図で表せない所 (小さな文字・細い線など) だけ、その絵の専用のブロックを足し、境目が見えないように縁の色をまわりへ合わせる。
    /// 基準の絵と専用のブロックは 1 枚に並べて、色違いなしのセットと同じやり方で作る (縮小率・ブロックの共有・縮小記録・拡大記録・RDO が使える)。
    /// 地図は絵の中の位置で読むので、アトラスの中でブロックがどう並んでいてもよい。
    /// 透明な所のある絵では、不透明度は基準の絵のものを使う。基準と違う所は専用のブロックになり、そこが透けるなら、下になる基準の絵をその色違いでは描かない。
    /// 描く側の計算は SpriteVariantCompressor.hlsl の SVC_SharedColor。
    /// </summary>
    public static partial class SpriteVariantBuilder
    {
        /// <summary>カラーシフト区画の読み書きと計算 (ビルドと描き戻しで共通)。</summary>
        internal static class SharedMap
        {
            /// <summary>色違い k の地図が、縦に並べた地図の何段目か (追加の色違いは SvcSetData.MapRow)。地図は RGB = ずれ、A = 倍率 (3 色共通) で、基準以外の絵の数だけ並ぶ。</summary>
            public static int Row(int variant, int baseVariant) => variant > baseVariant ? variant - 1 : variant;

            /// <summary>
            /// 基準の絵の画素 rgb (0〜255) に、色違い k の地図を当てる。x, y = 基準の絵の連続座標 (画素の中心 = 整数 + 0.5)。
            /// white = 2 枚目の地図 (白さの係数) までのテクセル数 (0 = 無い)。白さ = R・G・B の最小。白い所と色の付いた所を別々に動かせるので、
            /// 白い柄を残したまま地の色相だけを変えられる (倍率が 3 色共通の 1 枚目だけだと、白まで色が付く)。
            /// 2 枚目の A は中間の明るさ (4 × 明るさ × (1 − 明るさ) に掛けて足す。黒と白は変えない)。ガンマを変えたような、倍率だけでは表せない明暗の変化に使う。
            /// 2 枚のときは、倍率・白さとも白 (1) を基準に測る。白い所はずれだけで決まり、8 ビットに丸めても白のまま残る。
            /// </summary>
            public static void Apply(Color32[] map, int mw, int nx, int ny, int row, float x, float y, int W, int H, ref float r, ref float g, ref float b, int white = 0)
            {
                float fx = Mathf.Clamp(x / W * (nx - 1), 0, nx - 1), fy = Mathf.Clamp(y / H * (ny - 1), 0, ny - 1);
                int x0 = Math.Min((int)fx, nx - 2), y0 = Math.Min((int)fy, ny - 2);
                fx -= x0;
                fy -= y0;
                int o = (row * ny + y0) * mw + x0;
                float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
                Color32 a = map[o], c = map[o + 1], d = map[o + mw], e = map[o + mw + 1];
                float gain = a.a * w00 + c.a * w10 + d.a * w01 + e.a * w11;
                float s = 0, tone = 0, mid = white > 0 ? 1f : 0.5f, ur = 128, ug = 128, ub = 128;
                if (white > 0)
                {
                    o += white;
                    (a, c, d, e) = (map[o], map[o + 1], map[o + mw], map[o + mw + 1]);
                    s = Math.Min(r, Math.Min(g, b)) / 255f - 1f;
                    ur = a.r * w00 + c.r * w10 + d.r * w01 + e.r * w11;
                    ug = a.g * w00 + c.g * w10 + d.g * w01 + e.g * w11;
                    ub = a.b * w00 + c.b * w10 + d.b * w01 + e.b * w11;
                    float l = Luma(r, g, b) / 255f;
                    tone = (a.a * w00 + c.a * w10 + d.a * w01 + e.a * w11 - 128f) / 127f * 4f * l * (1f - l);
                    (a, c, d, e) = (map[o - white], map[o - white + 1], map[o - white + mw], map[o - white + mw + 1]);
                }

                r = One(r, a.r * w00 + c.r * w10 + d.r * w01 + e.r * w11, gain, mid, ur, s, tone);
                g = One(g, a.g * w00 + c.g * w10 + d.g * w01 + e.g * w11, gain, mid, ug, s, tone);
                b = One(b, a.b * w00 + c.b * w10 + d.b * w01 + e.b * w11, gain, mid, ub, s, tone);
            }

            // ずれ = (値 − 128) / 127 (±1)、倍率 − 1 = (値 − 128) / 127 × 2 (±2)。0 がちょうど表せるので、変わらない所の色は変わらない
            static float One(float v, float off, float gain, float mid, float u, float s, float tone)
            {
                v /= 255f;
                return Mathf.Clamp01(v + (off - 128f) / 127f + (gain - 128f) / 127f * 2f * (v - mid) + (u - 128f) / 127f * 2f * s + tone) * 255f;
            }

            /// <summary>描いた絵 (色違い k) のうち、基準の絵を読んだ画素に地図を当てる。pos = 画素ごとの、作業用の画像の連続座標 (x が負 = 地図を当てない所)。</summary>
            public static void ApplyTo(SvcSetData d, int k, Color32[] px, float[] pos, int W)
            {
                if (!d.IsAddOn && k == d.sharedBase) return;
                var map = d.MapPixels(out int mw, out _);
                if (map == null) return;
                int row = d.MapRow(k), white = d.mapWhite ? d.mapNodesY * d.MapCount * mw : 0, bw = d.report.indexRect.width, bh = d.report.indexRect.height;
                Parallel.For(0, px.Length / W, y =>
                {
                    for (int i = y * W; i < (y + 1) * W; i++)
                    {
                        if (pos[i * 2] < 0) continue;
                        float r = px[i].r, g = px[i].g, b = px[i].b;
                        Apply(map, mw, d.mapNodesX, d.mapNodesY, row, pos[i * 2], pos[i * 2 + 1], bw, bh, ref r, ref g, ref b, white);
                        px[i] = new Color32((byte)(r + 0.5f), (byte)(g + 0.5f), (byte)(b + 0.5f), px[i].a);
                    }
                });
            }
        }

        const float SharedSeamLength = 5f;   // 専用のブロックの縁の色をまわりへ合わせる補正が消えるまでの長さ (画素)
        const int SharedRounds = 4;
        static readonly float[] AutoCells = { 6f, 8f, 10f, 14f, 20f, 28f, 40f }; // 間隔が自動のときに試す値
        const float MapSmooth = 0.3f; // 地図の、となりの点との差に付ける重み
        static readonly float[] MapSmoothPacked = { 3f, 30f }; // 圧縮する地図の重み (よい方を使う)。なめらかな方が圧縮の誤差が減り、差し引きで 0.5〜1.5 dB よい
        const float ShiftTwoMapsMinError = 0.01f, ShiftTwoMapsGain = 0.95f; // 地図を 2 枚にする条件: 1 枚で残る差 (FLIP) がこれより大きく、この割合より減る
        const int SharedBlockTexels = 24;    // 専用のブロックの一辺の目安 (のりしろ込みのテクセル)
        internal const int SharedMaxVariants = 60; // 区間ごとの描く色違いのビット (long) に、共通の絵の分も入る数 (20 枚を超えたときの頂点の持ち方は SvcSetData.VertexMask)

        /// <summary>このビルドでカラーシフトを使うか (色違いが 1 枚だけなら使わない。追加の色違いは 1 枚でも、ベースがカラーシフトなら使う)。s は ColorMethod.Resolve を済ませたもの。</summary>
        internal static bool UsesShared(SpriteVariantBuildSettings s, int variants) =>
            s.HasBase ? s.useShift ?? ColorMethod.BaseIsShift(s.baseSetGuid) : variants > 1 && (s.useShift ?? s.AsksShift);

        /// <summary>専用のブロックを、インデックスの圧縮のブロックの切れ目にそろえて詰める (切ると、関係の無いとなりのブロックと同じ圧縮のブロックに入り、境目の近くが崩れる。測るときの比べ用)。</summary>
        internal static bool AlignOwnBlocks = true;

        internal static SvcSetData BuildShared(IList<Texture2D> sources, IList<string> sourcePaths, SpriteVariantBuildSettings settings, IList<string> variantNames, out string logText)
        {
            if (settings.HasBase) return BuildSharedAddOn(sources, sourcePaths, settings, variantNames, out logText);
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
            if (!string.IsNullOrEmpty(settings.subAssetPattern)) throw new InvalidOperationException(SVCLoc.T("「カラーシフト」は複数の Sprite を入れるセットでは使えません", "\"Color Shift\" cannot be used with sub-assets"));
            if (K > SharedMaxVariants) throw new InvalidOperationException(SVCLoc.T($"「カラーシフト」は {SharedMaxVariants} 枚までです", $"\"Color Shift\" supports up to {SharedMaxVariants} images"));
            var src = new Color32[K][];
            bool alpha = false; // 透明な所のある絵がある
            for (int k = 0; k < K; k++)
            {
                src[k] = TextureUtil.ReadSourcePixels(sources[k], out int w, out int h);
                if (k == 0) (W, H) = (w, h);
                else if (w != W || h != H) throw new InvalidOperationException(SVCLoc.T($"画像サイズが違います: {sources[k].name} は {w}x{h} (1 枚目は {W}x{H})", $"Image size differs: {sources[k].name} is {w}x{h} (first is {W}x{H})"));
                src[k] = AntiAlias.Source(Retouch.Apply(src[k], W, H, settings.retouch, k), W, H, sources[k], settings, k);
                alpha |= src[k].Any(c => c.a < 255);
            }

            // ---------------------------------------------------------- 共通の絵: 大部分が同じ絵の組 (トランプなど) は、どの色違いでもない共通の絵を基準にする。
            // 以後 K は共通の絵も入れた数 (共通の絵は最後)、KV は色違いの数
            int KV = K;
            var names = variantNames.ToList();
            var common = CommonPicture(src, W, H, out float agree);
            if (common != null)
            {
                src = src.Append(common).ToArray();
                names.Add(SVCLoc.T("共通の絵", "common picture"));
                K++;
                log.AppendLine($"  common picture: {agree:P1} of the pixels agree");
            }

            Lap("common picture");

            // ---------------------------------------------------------- 縮小 (「縮小率」)。以後 W・H・src は縮小した絵、fullW・fullH・full は元の大きさの絵
            var full = src;
            int fullW = W, fullH = H;
            src = ShrinkForShift(full, fullW, fullH, settings, settings.retouch, alpha, out float ds, out W, out H);

            int N = W * H, f = SVCFormats.Block(settings.indexBlock), quality = settings.compressionQuality;
            // 地図は縦に並べるので、枚数が多くてもテクスチャの高さが 4096 に収まる間隔にする (Plan の limit)
            float tol = Mathf.Clamp(settings.sharedTolerance, 1, 50) / 100f;
            float loose = Mathf.Clamp(settings.sharedMiddle, 0, 300) / 100f; // 中間の見た目の、許容誤差に対する割合
            if (common != null) loose = 0; // 共通の絵が基準のとき (絵の大部分が同じ) は、違う所がはっきり違うので使わない
            // 専用のブロックのまわりに付ける、となりの絵の幅。補間で外の色を拾わないため (FSR 1 は 2 画素先まで読む)
            int gut = settings.filterMode == SVCFilter.Easu ? 2 : 1;
            int B = Math.Max(16, (SharedBlockTexels + f - 1) / f * f) - 2 * gut;
            var rgb = src.Select(ToRgb).ToArray();
            var al = src.Select(p => alpha ? ToAlpha(p) : null).ToArray(); // 不透明度 (不透明な絵だけなら null)
            Lap("read");

            // ---------------------------------------------------------- 計画: 基準の絵・地図・専用のブロックを決める。地図は 2 通り (1 枚 / 白さの係数を足した 2 枚) 試して、小さくなる方を使う
            int bh = (H + f - 1) / f * f, gx = (W + B - 1) / B, gy = (H + B - 1) / B;
            var truth = rgb.Select((p, k) => ToRgba(p, al[k])).ToArray();
            // ブロックごとの許容誤差: その絵をそのまま圧縮しても出る誤差 × ノイズ許容度の 2 倍までは、専用のブロックにしても良くならないので見逃す
            // (レースのような細かい柄は、圧縮だけで許容誤差を超える)
            float noise = 2f * Mathf.Clamp01(settings.noiseTolerance);
            var allow = new float[K][];
            for (int k = 0; k < K; k++)
            {
                allow[k] = Enumerable.Repeat(tol, gx * gy).ToArray();
                if (noise <= 0) continue;
                int aw = (W + f - 1) / f * f;
                var dec = SVCFormats.CompressIndex(PadEdge(src[k], W, H, aw, bh), aw, bh, settings.indexBlock, Math.Min(quality, 50), out string cerr, out _);
                if (dec == null) throw new InvalidOperationException(settings.indexBlock + ": " + cerr);
                if (aw != W) dec = CropCorner(dec, aw, W, H);
                var self = BlockScore(Flip.Map(truth[k], ToRgba(ToRgb(dec), alpha ? ToAlpha(dec) : null), W, H), W, H, B, gx, gy);
                for (int i = 0; i < self.Length; i++) allow[k][i] = Math.Max(tol, self[i] * noise);
            }

            Lap("compression noise");
            // 手直しの own: 差が小さくても専用のブロックにする所
            var asked = Enumerable.Range(0, K).Select(k => k < KV ? AskedOwn(settings.retouch, k, fullW, fullH, W, H) : null).ToArray();
            bool[] AskedCells(int k)
            {
                var c = new bool[gx * gy];
                if (asked[k] != null)
                    for (int i = 0; i < asked[k].Length; i++)
                        if (asked[k][i]) c[i / W / B * gx + i % W / B] = true;
                return c;
            }

            // 基準の絵: 小さくした絵で、ほかの絵を一番よく表せるもの
            int ChooseBase(float cell, bool white)
            {
                int q = K > 6 ? 4 : 2, hw = Math.Max(8, W / q), hh = Math.Max(8, H / q);
                var tinyA = new float[K][];
                var tiny = rgb.Select((x, k) => Shrink(x, al[k], W, H, hw, hh, out tinyA[k])).ToArray();
                var none = new bool[hw * hh];
                var err = new double[K];
                Parallel.For(0, K * K, i =>
                {
                    int b = i / K, t = i % K;
                    if (b == t) return;
                    var g = Predict(FitMap(tiny[b], tiny[t], FitWeight(none, tinyA[b], tinyA[t]), hw, hh, cell / q, white, out int nx0, out int ny0), nx0, ny0, tiny[b], hw, hh);
                    double e = 0;
                    if (alpha)
                    {
                        // 乗算済みの色と、不透明度の差
                        for (int j = 0; j < g.Length; j++) e += Math.Abs(g[j] * tinyA[b][j / 3] - tiny[t][j] * tinyA[t][j / 3]) + Math.Abs(tinyA[b][j / 3] - tinyA[t][j / 3]);
                    }
                    else
                        for (int j = 0; j < g.Length; j++) e += Math.Abs(g[j] - tiny[t][j]);
                    lock (err) err[b] += e / g.Length;
                });
                int best = 0;
                for (int k = 1; k < K; k++) if (err[k] < err[best]) best = k;
                return best;
            }

            // 間隔ごとに、専用のブロックの数を 2 回の当てはめで見積もり、専用のブロックとカラーシフト区画の合計 (メモリ) が一番小さい間隔にする。
            // 間隔をインデックスの圧縮のブロックの倍数にそろえても良くならない (なめらかにつなぐので、ブロックの切れ目と関係しない) ので、そろえない
            const float CoarserGain = 0.95f;
            float ChooseCell(int b)
            {
                float limit = H / (4096f / Math.Max(1, K - 1) - 2);
                int slot = (B + 2 * gut + f - 1) / f * f;
                double blockBytes = slot * slot * 16.0 / (f * f) * 1.2 + 100; // 1.2 = 拡大記録と詰めたときの空き、100 = 描く四角形 (横につながる分は減る)
                var cost = new double[AutoCells.Length];
                double Cost(int i)
                {
                    if (i < 0 || i >= cost.Length) return double.MaxValue;
                    if (cost[i] > 0) return cost[i];
                    if (AutoCells[i] < limit) return cost[i] = double.MaxValue;
                    int count = 0, nodes = 0;
                    for (int k = 0; k < K; k++)
                    {
                        if (k == b) continue;
                        var sel = new bool[gx * gy];
                        float[] score = null;
                        for (int round = 0; round < 2; round++)
                        {
                            var map = FitMap(rgb[b], rgb[k], FitWeight(MaskOf(sel, gx, B, W, H), al[b], al[k]), W, H, AutoCells[i], false, out int mx, out int my);
                            nodes = mx * my;
                            score = BlockScore(Flip.Map(truth[k], ToRgba(Predict(map, mx, my, rgb[b], W, H), al[b]), W, H), W, H, B, gx, gy);
                            for (int j = 0; j < sel.Length; j++) sel[j] = score[j] > allow[k][j];
                        }

                        // 中間の見た目の許容誤差に収まるブロックは、あとで専用でなくなる
                        count += sel.Where((v, j) => v && (loose <= 1f || score[j] > MiddleLimit(allow[k][j], tol, loose))).Count();
                    }

                    cost[i] = count * blockBytes + nodes * 4.0 * (K - 1);
                    log.AppendLine($"  spacing {AutoCells[i]} px: {count} own blocks, about {cost[i] / 1024:F0} KB");
                    return cost[i];
                }

                int at = Array.IndexOf(AutoCells, SpriteVariantBuildSettings.DefaultMapCell);
                // となりの間隔の方が小さくなる限り、そちらへ動く。粗くする方は画質が下がりやすく、区画を 2 枚にしたときの分も
                // 見積もりに入っていないので、はっきり小さくなるときだけ
                int dir = Cost(at - 1) < Cost(at) ? -1 : 1;
                while (Cost(at + dir) < Cost(at) * (dir < 0 ? 1 : CoarserGain)) at += dir;
                return Math.Max(AutoCells[at], limit);
            }

            // 間隔が自動なら、基準の絵を先に決めて、専用のブロックとカラーシフト区画を合わせて一番小さくなる間隔を探す
            // (細かくすると、カラーシフト区画は大きくなるが、専用のブロックが減る)
            float mapCell = settings.MapCell;
            int fixedBase = common != null ? KV : -1;
            if (settings.sharedMapCell <= 0 && common != null) mapCell = Math.Max(W, H); // 大部分の色が同じなので、区画は一番小さい 2 × 2 点で足りる
            else if (settings.sharedMapCell <= 0)
            {
                Progress(SVCLoc.T("カラーシフト区画の間隔を選んでいます", "Choosing the color shift grid spacing"), 0.04f);
                fixedBase = ChooseBase(mapCell, false);
                mapCell = ChooseCell(fixedBase);
                Lap("grid spacing");
            }

            ShiftPlan Plan(bool white, float from, float to)
            {
                // 2 枚にするときは、同じ容量になるように点を粗くする
                float limit = H / (4096f / (Math.Max(1, K - 1) * (white ? 2 : 1)) - 2);
                var p = new ShiftPlan { white = white, cell = Mathf.Max(mapCell * (white ? 1.4142f : 1f), limit), own = new bool[K][], maps = new Color32[K][] };
                p.baseK = fixedBase >= 0 ? fixedBase : ChooseBase(p.cell, white);
                Progress(SVCLoc.T("カラーシフト区画を作成中", "Fitting the color shift grid"), from);
                // 絵ごとに、地図と専用のブロックを決める。圧縮する前の基準の絵で比べる: 圧縮のノイズは専用のブロックにしても同じだけ出るので、
                // 数に入れると、色の変化を表せている所まで専用のブロックになる (細かい柄では、ノイズだけで許容誤差を超える)
                var A0 = rgb[p.baseK];
                for (int k = 0; k < K; k++)
                {
                    if (k == p.baseK) continue;
                    var T = rgb[k];
                    var must = AskedCells(k);
                    bool[] sel = (bool[])must.Clone();
                    float[] score = null;
                    for (int round = 0; round < SharedRounds; round++)
                    {
                        Progress(SVCLoc.T($"カラーシフト区画を作成中 ({names[k]})", $"Fitting the color shift grid ({names[k]})"), Mathf.Lerp(from, to, (k + round / (float)SharedRounds) / K));
                        var m = MaskOf(sel, gx, B, W, H);
                        p.maps[k] = FitMap(A0, T, FitWeight(m, al[p.baseK], al[k]), W, H, p.cell, white, out p.nx, out p.ny);
                        if (round == SharedRounds - 1)
                        {
                            p.maps[k] = KeepContrast(p.maps[k], A0, T, FitWeight(m, al[p.baseK], al[k]), W, H, p.nx, p.ny, white);
                            break;
                        }

                        var P = Predict(p.maps[k], p.nx, p.ny, A0, W, H);
                        // 1・2 回目は地図だけで描いた絵の差から選び直し、そのあとは縁を合わせた絵で足りない所を足す
                        if (round >= 2) P = Membrane(P, T, m, W, H, al[p.baseK], al[k]);
                        score = BlockScore(Flip.Map(truth[k], ToRgba(P, round >= 2 ? Choose(m, al[k], al[p.baseK]) : al[p.baseK]), W, H), W, H, B, gx, gy);
                        for (int i = 0; i < sel.Length; i++) sel[i] = must[i] || score[i] > allow[k][i] || round >= 2 && sel[i];
                    }

                    p.own[k] = sel;
                    var rest = score.Where((v, i) => !sel[i]).ToArray();
                    p.error += (rest.Length > 0 ? rest.Average() : 0) / (K - 1);
                }

                p.count = p.own.Where(o => o != null).Sum(o => o.Count(v => v));
                log.AppendLine($"  {(white ? "2 maps" : "1 map")}, {p.cell:F1} px: base {names[p.baseK]}, own blocks " +
                               string.Join(" / ", p.own.Where(o => o != null).Select(o => $"{o.Count(v => v) / (float)o.Length:P1}")) + $", difference left {p.error * 100:F2} %");
                return p;
            }

            var plan = Plan(false, 0.05f, 0.35f);
            // 2 枚にするのは、専用のブロックが 1 割以上 (絵 1 枚の 2 % より多く) 減るか、専用のブロックを増やさずに残る差が減るとき
            // (描くときの読み込みが 1 回増えるので、差が小さければ 1 枚のまま。容量は点を粗くしてあるので同じ)
            if (common == null && (plan.count > gx * gy * 0.02f || plan.error > ShiftTwoMapsMinError))
            {
                var two = Plan(true, 0.35f, 0.65f);
                bool fewer = two.count < plan.count * 0.9f && plan.count - two.count > gx * gy * 0.02f;
                bool closer = two.count <= plan.count * 1.02f && plan.error > ShiftTwoMapsMinError && two.error < plan.error * ShiftTwoMapsGain;
                if (fewer || closer) plan = two;
            }

            int baseK = plan.baseK, nx = plan.nx, ny = plan.ny, layers = plan.white ? 2 : 1;
            var own = plan.own;
            var maps = plan.maps;
            Lap("maps and own blocks");

            // ---------------------------------------------------------- 中間の見た目: 許容誤差を少し超えただけの専用のブロックは、基準の絵の方を色違いの間の見た目にして無くす
            float[] middle = null; // 描き換えた基準の絵 (null = 描き換えない)
            int middlePlaces = 0, middleSaved = plan.count;
            if (loose > 0 && plan.count > 0)
            {
                Progress(SVCLoc.T("中間の見た目で共有できるブロックを探しています", "Looking for blocks that can share a middle look"), 0.65f);
                middle = MiddleBase(plan, rgb, al, truth, allow, tol, loose, AskedCells, W, H, B, gx, gy, out middlePlaces, log);
                maps = plan.maps;
                middleSaved -= plan.count;
                Lap("middle look");
            }

            var A = (float[])(middle ?? rgb[baseK]).Clone();
            // 描き換えた基準の絵 (作業の大きさと、縮小する前の大きさ)。元画像 (src・full) は、比べるのに使うのでそのまま残す
            Color32[] baseSmall = src[baseK], baseFull = full[baseK];
            if (middle != null)
            {
                var change = middle.Select((v, i) => (v - rgb[baseK][i]) * 255f).ToArray();
                static byte B8(float v) => (byte)(Mathf.Clamp(v, 0, 255) + 0.5f);
                baseSmall = baseSmall.Select((c, i) => new Color32(B8(c.r + change[i * 3]), B8(c.g + change[i * 3 + 1]), B8(c.b + change[i * 3 + 2]), c.a)).ToArray();
                if (ds >= 1f) baseFull = baseSmall;
                else
                {
                    baseFull = (Color32[])baseFull.Clone();
                    Parallel.For(0, fullH, y =>
                    {
                        for (int x = 0; x < fullW; x++)
                        {
                            var v = Bilinear(change, W, H, (x + 0.5f) / fullW * W - 0.5f, (y + 0.5f) / fullH * H - 0.5f);
                            var c = baseFull[y * fullW + x];
                            baseFull[y * fullW + x] = new Color32(B8(c.r + v.x), B8(c.g + v.y), B8(c.b + v.z), c.a);
                        }
                    });
                }
            }

            // ---------------------------------------------------------- 専用のブロック: 横につながったものを 1 つの四角形にして、基準の絵の上の段に並べる
            var runs = new List<(int k, int x, int y, int w, int h)>();
            int maxRun = (W / f * f - 2 * gut) / B;
            if (maxRun < 1) throw new InvalidOperationException(SVCLoc.T($"「カラーシフト」には画像が小さすぎます (縮小したあとの幅 {W})", $"The images are too small for \"Color Shift\" (width {W} after downscaling)"));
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

            // 専用のブロックの色: 縁の色をまわりへ合わせたもの
            var ownPx = own.Select(o => o == null ? null : MaskOf(o, gx, B, W, H)).ToArray(); // 画素ごとの、専用のブロックで描く所
            var drawnOwn = new float[K][];
            void Blend()
            {
                for (int k = 0; k < K; k++)
                    drawnOwn[k] = k == baseK || !ownPx[k].Any(v => v) ? null : Membrane(Predict(maps[k], nx, ny, A, W, H), rgb[k], ownPx[k], W, H, al[baseK], al[k]);
            }

            Color32[] Picture(int k)
            {
                var p = new Color32[N];
                var R = drawnOwn[k];
                for (int i = 0; i < N; i++) p[i] = new Color32((byte)(R[i * 3] * 255 + 0.5f), (byte)(R[i * 3 + 1] * 255 + 0.5f), (byte)(R[i * 3 + 2] * 255 + 0.5f), alpha ? src[k][i].a : (byte)255);
                return p;
            }

            Blend();
            // 使い回し: 違う所を一続きの違いごとに切り出し、同じ絵を 1 つにまとめる。格子のブロックより小さくなるときだけ使う
            var stored = runs.OrderByDescending(r => r.w).ThenBy(r => r.k).ThenBy(r => r.y).ThenBy(r => r.x).Select(r => (r.k, r: new RectInt(r.x, r.y, r.w, r.h))).ToList();
            var places = stored.Select((s, i) => new OwnPlace { slot = i, rect = s.r, mask = 1L << s.k }).ToList();
            bool reuse = false;
            if (settings.reuseBlocks && runs.Count > 1)
            {
                Progress(SVCLoc.T("色違い特有のブロックの、同じ絵を探しています", "Looking for repeated variant-only pictures"), 0.66f);
                double plain = OwnBytes(stored.Select(s => s.r), places.Count, gut, f);
                var perK = new List<RectInt>[K];
                bool clear = false; // 基準の絵を隠さないと描けない (透ける所がある) 違いがある
                Parallel.For(0, K, k =>
                {
                    if (drawnOwn[k] == null) return;
                    var P = Predict(maps[k], nx, ny, A, W, H);
                    var R = drawnOwn[k];
                    var diff = new bool[N];
                    for (int i = 0; i < N; i++)
                    {
                        if (!ownPx[k][i]) continue;
                        float at = alpha ? al[k][i] : 1f, a0 = alpha ? al[baseK][i] : 1f;
                        diff[i] = asked[k] != null && asked[k][i] || Math.Abs(at - a0) > UnitDiff ||
                                  Math.Max(at, a0) * Math.Max(Math.Abs(R[i * 3] - P[i * 3]), Math.Max(Math.Abs(R[i * 3 + 1] - P[i * 3 + 1]), Math.Abs(R[i * 3 + 2] - P[i * 3 + 2]))) > UnitDiff;
                    }

                    perK[k] = UnitRects(diff, W, H, B, Math.Min(UnitWhole, W / f * f - 2 * gut));
                    if (!alpha) return;
                    foreach (var r in perK[k])
                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                                if (src[k][y * W + x].a < 255 && src[baseK][y * W + x].a > 0 &&
                                    (Math.Abs(src[k][y * W + x].a - src[baseK][y * W + x].a) > 1 || src[k][y * W + x].a > 0)) clear = true;
                });
                if (!clear)
                {
                    var before = (ownPx, drawnOwn);
                    ownPx = perK.Select((l, k) =>
                    {
                        if (k == baseK) return null;
                        var m = new bool[N];
                        foreach (var r in l ?? new List<RectInt>())
                            for (int y = r.yMin; y < r.yMax; y++)
                                for (int x = r.xMin; x < r.xMax; x++) m[y * W + x] = true;
                        return m;
                    }).ToArray();
                    drawnOwn = new float[K][];
                    Blend();
                    var units = perK.SelectMany((l, k) => (l ?? new List<RectInt>()).Select(r => (k, r))).ToList();
                    var (sl, pl) = ShareUnits(units, Enumerable.Range(0, K).Select(k => drawnOwn[k] == null ? null : Picture(k)).ToArray(), W, H, tol * UnitTolerance, true);
                    double shared = OwnBytes(sl.Select(s => s.r), pl.Count, gut, f);
                    reuse = shared < plain * UnitGain;
                    log.AppendLine($"  repeated pictures: {units.Count} pieces -> {sl.Count} pictures in {pl.Count} places, about {shared / 1024:F0} KB (grid blocks {stored.Count}, {plain / 1024:F0} KB){(reuse ? "" : ", not used")}");
                    if (reuse) (stored, places) = (sl.Select(s => (s.k, s.r)).ToList(), pl);
                    else (ownPx, drawnOwn) = before;
                }
                else log.AppendLine("  repeated pictures: not used (translucent pieces over the base image)");

                Lap("repeated pictures");
            }

            var shelves = new List<(int x, int y, int h)>(); // 段ごとの、使った幅・下端・高さ
            int cellH = B + 2 * gut, top = bh;
            var slots = new (int k, int x, int y, int w, int h, int sx, int sy, int sw, int sh)[stored.Count];
            foreach (int i in reuse ? Enumerable.Range(0, stored.Count).OrderByDescending(i => stored[i].r.height).ThenByDescending(i => stored[i].r.width) : Enumerable.Range(0, stored.Count))
            {
                var (k, r) = stored[i];
                int high = reuse ? (r.height + 2 * gut + f - 1) / f * f : cellH;
                int need = (r.width + 2 * gut + f - 1) / f * f, s = shelves.FindIndex(u => u.x + need <= W && u.h >= high);
                if (s < 0)
                {
                    s = shelves.Count;
                    shelves.Add((0, top, high));
                    top += high;
                }

                slots[i] = (k, r.x, r.y, r.width, r.height, shelves[s].x, shelves[s].y, need, reuse ? r.height + 2 * gut : cellH);
                shelves[s] = (shelves[s].x + need, shelves[s].y, shelves[s].h);
            }

            // ---------------------------------------------------------- 1 枚に並べた絵 (基準の絵 + 専用のブロック。空きは透明)
            int ch = H, fullC = fullH;
            if (slots.Length > 0)
            {
                ch = (top + 3) / 4 * 4;
                fullC = ch;
                if (ds < 1f)
                {
                    // 縮小する前の絵も同じ並びで作る。縦の倍率が基準の絵とそろう高さを選ぶ (拡大記録が、縮小する前の絵の同じ位置から細かさを取り戻せるように)
                    double ratio = fullH / (double)H, bestErr = double.MaxValue;
                    int need = ch;
                    for (int h = need; h < need + 64; h += 4)
                    {
                        int hi = (int)Math.Round(h * ratio);
                        double e = Math.Abs(hi / (double)h - ratio);
                        if (e < bestErr - 1e-9) (bestErr, ch, fullC) = (e, h, hi);
                    }
                }
            }

            var small = new Color32[W * ch];
            for (int y = 0; y < Math.Min(ch, bh); y++) Array.Copy(baseSmall, Math.Min(y, H - 1) * W, small, y * W, W);
            var slotAt = new int[W * ch]; // 画素 → 専用のブロックの番号 + 1
            var fix = new float[K][];     // 縁の色をまわりへ合わせる補正
            for (int k = 0; k < K; k++)
            {
                if (drawnOwn[k] == null) continue;
                var R = drawnOwn[k];
                fix[k] = new float[R.Length];
                for (int i = 0; i < R.Length; i++) fix[k][i] = R[i] - rgb[k][i];
                for (int j = 0; j < slots.Length; j++)
                {
                    var s = slots[j];
                    if (s.k != k) continue;
                    for (int y = 0; y < s.sh; y++)
                        for (int x = 0; x < s.w + 2 * gut; x++)
                        {
                            int o = (Mathf.Clamp(s.y + y - gut, 0, H - 1) * W + Mathf.Clamp(s.x + x - gut, 0, W - 1)) * 3, q = (s.sy + y) * W + s.sx + x;
                            slotAt[q] = j + 1;
                            small[q] = new Color32((byte)(R[o] * 255 + 0.5f), (byte)(R[o + 1] * 255 + 0.5f), (byte)(R[o + 2] * 255 + 0.5f), alpha ? src[k][o / 3].a : (byte)255);
                        }
                }
            }

            var canvas = small;
            if (ds < 1f)
            {
                canvas = new Color32[fullW * fullC];
                float sx = W / (float)fullW, sy = ch / (float)fullC;
                Parallel.For(0, fullC, y =>
                {
                    float wy = (y + 0.5f) * sy;
                    for (int x = 0; x < fullW; x++)
                    {
                        if (y < fullH || wy < bh)
                        {
                            canvas[y * fullW + x] = baseFull[Math.Min(y, fullH - 1) * fullW + x];
                            continue;
                        }

                        float wx = (x + 0.5f) * sx;
                        int j = slotAt[Math.Min(ch - 1, (int)wy) * W + Math.Min(W - 1, (int)wx)] - 1;
                        if (j < 0) continue;
                        var s = slots[j];
                        float tx = Mathf.Clamp(s.x - gut + wx - s.sx, 0.5f, W - 0.5f), ty = Mathf.Clamp(s.y - gut + wy - s.sy, 0.5f, H - 0.5f);
                        float at = 255;
                        var c = (alpha ? BilinearAlpha(full[s.k], fullW, fullH, tx / W * fullW - 0.5f, ty / H * fullH - 0.5f, out at)
                            : Bilinear(full[s.k], fullW, fullH, tx / W * fullW - 0.5f, ty / H * fullH - 0.5f)) + Bilinear(fix[s.k], W, H, tx - 0.5f, ty - 0.5f) * 255f;
                        canvas[y * fullW + x] = new Color32((byte)(Mathf.Clamp(c.x, 0, 255) + 0.5f), (byte)(Mathf.Clamp(c.y, 0, 255) + 0.5f), (byte)(Mathf.Clamp(c.z, 0, 255) + 0.5f), (byte)(at + 0.5f));
                    }
                });
            }

            Lap("arrange own blocks");

            // ---------------------------------------------------------- 並べた絵を、色違いなしのセットと同じやり方で詰めて圧縮する (ブロックの共有・縮小記録・拡大記録・RDO など)
            var inner = settings.Clone();
            inner.useShift = inner.sharedBackground = false;
            inner.noVariants = true;
            inner.autoTune = inner.cropToContent = inner.alignVariants = inner.useSkinning = inner.generatePhysicsShape = false;
            inner.measureQuality = inner.measureBaseline = false;
            inner.sizeTarget = 0;
            inner.sourceAntialias = 0; // もうならしてある
            // 拡大記録・ならさない所の指定は、基準の絵のものだけ引き継ぐ (ほかの手直しは、もう当ててある)。座標は左上からなので、上に足した分だけずらす
            inner.retouch = settings.retouch.Where(r => (r.tool == "magnify" || r.tool == "keep") && (r.variant < 0 || r.variant == baseK)).Select(r =>
            {
                var c = r.Clone();
                c.variant = -1;
                c.y += fullC - fullH;
                return c;
            }).ToList();
            // 専用のブロックになった所の拡大の指定は、並べた先へ移す
            foreach (var r in settings.retouch.Where(r => r.tool == "magnify" && Retouch.Check(r, fullW, fullH) == null))
                foreach (var p in places.Where(p => r.variant < 0 || (p.mask >> r.variant & 1) != 0))
                {
                    var s = slots[p.slot];
                    float kx = W / (float)fullW, ky = H / (float)fullH, cx = fullW / (float)W, cy = fullC / (float)ch;
                    float x0 = Math.Max(r.x * kx, p.rect.xMin) - p.rect.x, x1 = Math.Min((r.x + r.w) * kx, p.rect.xMax) - p.rect.x;
                    float y0 = Math.Max((fullH - r.y - r.h) * ky, p.rect.yMin) - p.rect.y, y1 = Math.Min((fullH - r.y) * ky, p.rect.yMax) - p.rect.y;
                    if (x1 - x0 < 0.5f || y1 - y0 < 0.5f) continue;
                    if (p.turn == 2 || p.turn == 4) (x0, x1) = (s.w - x1, s.w - x0);
                    if (p.turn == 2 || p.turn == 6) (y0, y1) = (s.h - y1, s.h - y0);
                    var c = r.Clone();
                    c.variant = -1;
                    c.x = (s.sx + gut + x0) * cx;
                    c.w = Math.Max(1, Mathf.RoundToInt((x1 - x0) * cx));
                    c.y = fullC - (s.sy + gut + y1) * cy;
                    c.h = Math.Max(1, Mathf.RoundToInt((y1 - y0) * cy));
                    inner.retouch.Add(c);
                }

            if (ds < 1f) (inner.presetSmall, inner.presetSmallW, inner.presetSmallH) = (small, W, ch);
            inner.noRepair = true; // 並べた絵は大きいので、1 回の作り直しに 10 秒以上かかる
            (inner.mirrorAreaW, inner.mirrorAreaH) = (W, H);
            if (AlignOwnBlocks && slots.Length > 0) (inner.ownPieces, inner.ownPiecesFrom, inner.ownBlock) = (slots.Select(s => new RectInt(s.sx + gut, s.sy + gut, s.w, s.h)).ToArray(), bh, B);
            var tex = new Texture2D(fullW, fullC, TextureFormat.RGBA32, false) { name = names[baseK], hideFlags = HideFlags.HideAndDontSave };
            SvcSetData packed;
            string innerLog = null;
            try
            {
                tex.SetPixels32(canvas);
                tex.Apply(false, false);
                packed = MeasuredRefine.Build(inner, () => BuildDataOnce(new[] { tex }, new[] { SharedCanvasPath }, inner, new[] { names[baseK] }, out innerLog));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }

            foreach (var line in (innerLog ?? "").Split('\n'))
                if (line.Trim().Length > 0) log.AppendLine("  " + line.TrimEnd());
            Lap("pack and compress");

            // ---------------------------------------------------------- 実際に描かれる基準の絵で地図を解き直し、1 枚に並べる。圧縮は PackMap (粗い点の誤差は広い面のむらになるので、自動では画質を見て決める)
            var drawn = SVCRender.RenderVariant(packed, 0, 1, out int dw, out int dh, workScale: true);
            if (drawn == null || dw < W || dh < H) throw new InvalidOperationException("could not draw the base image");
            var drawnA = alpha ? new float[N] : null;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    var c = drawn[y * dw + x];
                    int o = (y * W + x) * 3;
                    (A[o], A[o + 1], A[o + 2]) = (c.r / 255f, c.g / 255f, c.b / 255f);
                    if (alpha) drawnA[o / 3] = c.a / 255f;
                }

            Color32[] SolveMaps(float smooth, int nx, int ny)
            {
                var map = new Color32[nx * ny * (K - 1) * layers];
                for (int k = 0; k < K; k++)
                {
                    if (k == baseK) continue;
                    var w = FitWeight(ownPx[k], drawnA, al[k]);
                    var m = KeepContrast(FitMap(A, rgb[k], w, W, H, nx, ny, plan.white, smooth), A, rgb[k], w, W, H, nx, ny, plan.white, smooth);
                    for (int l = 0; l < layers; l++) Array.Copy(m, l * nx * ny, map, (l * (K - 1) + SharedMap.Row(k, baseK)) * nx * ny, nx * ny);
                }

                return map;
            }

            // ---------------------------------------------------------- 区間を元の位置へ戻す: 並べた絵の区間を、基準の絵・専用のブロックの範囲ごとに切り取る
            var rects = new List<int>();
            var masks = new List<long>();
            var clips = new List<int>();
            var bilinear = new List<int>();
            const int S7 = DiceLayout.Stride;
            var qr = packed.QuadRects;
            var ir = packed.report.indexRect;
            double drawnArea = 0, pixels = 0, shrunk = 0, magnified = 0, reused = 0;
            // area = 並べた絵の中の範囲、(px, py) = 描く場所の左下、turn = 向き (OwnPlace)、again = 2 か所目より後 (使い回し)
            void Place(RectInt area, int px, int py, long mask, int turn = 0, bool again = false)
            {
                bool fx = turn == 2 || turn == 4, fy = turn == 2 || turn == 6;
                for (int r = 0; r < qr.Length / S7; r++)
                {
                    int o = r * S7, x0 = qr[o] + ir.x, y0 = qr[o + 1] + ir.y;
                    int cx0 = Math.Max(area.xMin, x0), cy0 = Math.Max(area.yMin, y0), cx1 = Math.Min(area.xMax, x0 + qr[o + 2]), cy1 = Math.Min(area.yMax, y0 + qr[o + 3]);
                    if (cx1 <= cx0 || cy1 <= cy0) continue;
                    int X(int a, int b) => px + (fx ? area.xMax - b : a - area.xMin); // 範囲 a〜b の、置いた先での左端
                    int Y(int a, int b) => py + (fy ? area.yMax - b : a - area.yMin);
                    int t = qr[o + 6];
                    if (turn != 0) t = t & ~7 | DiceLayout.Compose(turn, t & 7);
                    if (again) t |= DiceLayout.ReuseFlag;
                    rects.AddRange(new[] { X(x0, x0 + qr[o + 2]), Y(y0, y0 + qr[o + 3]), qr[o + 2], qr[o + 3], qr[o + 4], qr[o + 5], t });
                    clips.AddRange(new[] { X(cx0, cx1), Y(cy0, cy1), cx1 - cx0, cy1 - cy0 });
                    masks.Add(mask);
                    bilinear.Add(packed.IsBilinear(r) ? 1 : 0);
                    double a = (double)(cx1 - cx0) * (cy1 - cy0), ar = DiceLayout.AreaRatio(qr, r);
                    drawnArea += a;
                    pixels += mask == 0 ? a : a * Enumerable.Range(0, KV).Count(k => (mask >> k & 1) != 0) / KV;
                    if (ar < 1) shrunk += a;
                    if (ar > 1) magnified += a;
                    if ((t & DiceLayout.ReuseFlag) != 0) reused += a;
                }
            }

            foreach (var (area, mask) in reuse ? new List<(RectInt area, long mask)> { (new RectInt(0, 0, W, H), 0) } : BaseAreas(own, src, baseK, alpha, B, gx, gy, W, H)) Place(area, area.x, area.y, mask);
            var first = new bool[slots.Length];
            foreach (var p in places)
            {
                var s = slots[p.slot];
                Place(new RectInt(s.sx + gut, s.sy + gut, s.w, s.h), p.rect.x, p.rect.y, p.mask, p.turn, first[p.slot] || p.turn != 0);
                first[p.slot] = true;
            }

            // ---------------------------------------------------------- 書き出す内容
            GetSpriteInfo(sources[0], W, H, out Vector2 pivotPx, out float ppu);
            if (settings.pixelsPerUnit > 0) ppu = settings.pixelsPerUnit * W / fullW; // 縮小しても、表示の大きさは変えない
            var pivot = settings.pivot != SVCPivot.Source ? PivotFraction(settings.pivot, settings.customPivot) : new Vector2(pivotPx.x / W, pivotPx.y / H);
            var pr = packed.report;
            var report = new SpriteVariantReport
            {
                sourceWidth = W, sourceHeight = H, indexRect = new RectInt(0, 0, W, H), downscale = ds,
                indexFormat = settings.indexBlock.ToString(), indexBytes = pr.indexBytes,
                baselineFormat = settings.baselineBlock.ToString(), baselineBytesTotal = KV * SVCFormats.Bytes(settings.baselineBlock, fullW, fullH),
                mirror = pr.mirror, gridOffsetX = pr.gridOffsetX, gridOffsetY = pr.gridOffsetY, alignment = "", metric = (int)settings.qualityMetric,
                indexQuads = masks.Count, variantBlocks = masks.Count(m => m != 0 && (m >> baseK & 1) == 0),
                variantBlockAreaRatio = (float)(places.Sum(p => (double)p.rect.width * p.rect.height) / N), ownPlaces = places.Sum(p => BitCount(p.mask)), ownPictures = slots.Length,
                shrunkAreaRatio = (float)(shrunk / drawnArea), magnifiedAreaRatio = (float)(magnified / drawnArea), reusedAreaRatio = (float)(reused / drawnArea),
                rdoBlocks = pr.rdoBlocks, lz4BeforeRdo = pr.lz4BeforeRdo, lz4AfterRdo = pr.lz4AfterRdo,
                notes = SVCLoc.T($"カラーシフト: 基準の絵は「{names[baseK]}」。ほかの絵はカラーシフト区画と専用のブロックで描きます。",
                    $"Color shift: the base image is \"{names[baseK]}\"; the others are drawn with a color shift grid plus their own blocks."),
            };
            if (ds < 1f)
                report.notes += "\n" + SVCLoc.T($"縮小率 {ds:0.##}: 画質は元画像の大きさで描いて元画像と比べています (縮小で失われた分を含む。目安の画質も同じ縮小率で測ったもの)。",
                    $"Downscale {ds:0.##}: quality is measured by drawing at the original size and comparing with the original (including what downscaling lost; the reference uses the same downscale).");
            if (middlePlaces > 0)
                report.notes += "\n" + SVCLoc.T($"中間の見た目: 基準の絵の {middlePlaces} 箇所を色違いの中間の見た目に描き換えて、専用のブロックを {middleSaved} 個減らしました。",
                    $"Middle look: {middlePlaces} places of the base image were redrawn halfway between the variants, saving {middleSaved} own blocks.");
            var data = new SvcSetData
            {
                gridSize = settings.gridSize, variantNames = variantNames.ToArray(), indexWidth = packed.indexWidth, indexHeight = packed.indexHeight,
                pixelsPerUnit = ppu, heightScale = H / (float)fullH * fullW / W, pivot = pivot, plain = true,
                edgeInset = packed.edgeInset,
                indexBlock = packed.indexBlock, compressionQuality = quality, paletteFormat = SVCPaletteFormat.Uncompressed,
                sourceGuids = sourcePaths.Select(AssetDatabase.AssetPathToGUID).ToArray(), sourcePaths = sourcePaths.ToArray(),
                settings = ColorMethod.AsAsked(settings), report = report, builderVersion = BuilderVersion,
                diceBlock = packed.diceBlock > 0 ? packed.diceBlock : B, diceRects = rects.ToArray(), diceMasks = masks.ToArray(), diceClips = clips.ToArray(),
                diceBilinear = packed.diceBilinear != null && packed.diceBilinear.Length > 0 ? bilinear.ToArray() : null,
                indexPng = packed.indexPng, indexAstc = packed.indexAstc,
                sharedBase = baseK, sharedAlpha = alpha,
            };
            var others = Enumerable.Range(0, K).Where(k => k != baseK).ToArray(); // 地図の段の順 (SharedMap.Row)
            PackMap(data, SolveMaps, nx, ny, layers, settings, A, others.Select(k => rgb[k]).ToArray(), drawnA, others.Select(k => al[k]).ToArray(),
                others.Select(k => ownPx[k]).ToArray(), W, H, log);
            Lap("final maps");
            if (settings.generatePhysicsShape)
            {
                var shape = GetSourcePhysicsShape(sources[0], W, H);
                if (shape != null && shape.Count > 0) SetPhysicsShape(data, shape, "source");
                else if (alpha && TextureUtil.GenerateOutline(UnionAlpha(src, new RectInt(0, 0, W, H), W), W, H) is List<Vector2[]> outline)
                {
                    var half = new Vector2(W * 0.5f, H * 0.5f);
                    SetPhysicsShape(data, outline.Select(poly => poly.Select(v => v + half).ToArray()).ToList(), "alpha");
                }
            }

            // ---------------------------------------------------------- 画質 (シェーダーと同じ計算で描いて元画像と比べる)
            Progress(SVCLoc.T("画質を計測中", "Measuring quality"), 0.85f);
            MeasureShared(data, full.Take(KV).ToArray(), fullW, fullH, settings);
            Lap("quality");

            report.drawPixels = N + places.Sum(p => (long)p.rect.width * p.rect.height * BitCount(p.mask)) / Math.Max(1, KV); // 専用のブロックは基準の絵に重ねて描く (1 枚の平均)
            report.opaquePixels = N;
            report.baselineDrawPixels = N;
            if (alpha)
            {
                report.drawPixels = (long)pixels;
                report.opaquePixels = Enumerable.Range(0, N).Count(i => src.Any(p => p[i].a > 0));
                report.translucentRatio = (float)(src[baseK].Count(c => c.a > 0 && c.a < 255) / Math.Max(1, pixels));
                var mesh = sources.Select(SpriteMeshPixels).Where(a => a > 0).ToArray();
                report.baselineDrawPixels = (long)(mesh.Length > 0 ? mesh.Average() * N / ((double)fullW * fullH) : report.opaquePixels * 1.15);
            }

            report.distTextureBytes = pr.distTextureBytes + MapDistBytes(data);
            EstimateOtherBytes(data);
            log.AppendLine($"Total: {sw.Elapsed.TotalSeconds:F2}s");
            logText = log.ToString();
            return data;
        }

        /// <summary>地図の作り方 1 通りの結果。</summary>
        sealed class ShiftPlan
        {
            public bool white;      // 白さの係数の地図も持つ
            public float cell;
            public int baseK, nx, ny, count;
            public float error;     // 地図で描く所に残る差 (FLIP の目立ち度の平均)
            public bool[][] own;
            public Color32[][] maps;
        }

        /// <summary>並べた絵の仮のパス (元画像のファイルは無い)。</summary>
        internal const string SharedCanvasPath = "pvshared:canvas";

        static Vector3 Bilinear(Color32[] p, int W, int H, float x, float y) => Bilinear((i, c) => c == 0 ? p[i].r : c == 1 ? p[i].g : p[i].b, W, H, x, y);
        static Vector3 Bilinear(float[] p, int W, int H, float x, float y) => Bilinear((i, c) => p[i * 3 + c], W, H, x, y);

        static Vector3 Bilinear(Func<int, int, float> at, int W, int H, float x, float y)
        {
            x = Mathf.Clamp(x, 0, W - 1);
            y = Mathf.Clamp(y, 0, H - 1);
            int x0 = (int)x, y0 = (int)y, x1 = Math.Min(W - 1, x0 + 1), y1 = Math.Min(H - 1, y0 + 1);
            float fx = x - x0, fy = y - y0;
            var v = Vector3.zero;
            for (int c = 0; c < 3; c++)
                v[c] = Mathf.Lerp(Mathf.Lerp(at(y0 * W + x0, c), at(y0 * W + x1, c), fx), Mathf.Lerp(at(y1 * W + x0, c), at(y1 * W + x1, c), fx), fy);
            return v;
        }

        /// <summary>透明な所のある絵: 色は乗算済みにして混ぜて戻す。a = 不透明度 (0〜255)。</summary>
        static Vector3 BilinearAlpha(Color32[] p, int W, int H, float x, float y, out float a)
        {
            float t = Bilinear((i, c) => p[i].a, W, H, x, y).x;
            a = t;
            return t <= 0 ? Vector3.zero : Bilinear((i, c) => (c == 0 ? p[i].r : c == 1 ? p[i].g : p[i].b) * (float)p[i].a, W, H, x, y) / t;
        }

        /// <summary>画像の左下の w × h。</summary>
        internal static Color32[] CropCorner(Color32[] p, int W, int w, int h)
        {
            var o = new Color32[w * h];
            for (int y = 0; y < h; y++) Array.Copy(p, y * W, o, y * w, w);
            return o;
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
            MeasureReferenceSlope(r, settings, src, W, H, K, r.downscale, settings.downscaleMethod);
            (r.baselinePsnr, r.baselineSpotRatio, r.baselineBandRatio) = (new float[K], new float[K], new float[K]);
            (r.diffCellMedian, r.cellsBelowBaseline) = (new float[K], new float[K]);
            r.cellDiff = Enumerable.Repeat(float.NaN, K * NC).ToArray();
            var fmt = SVCFormats.ToTextureFormat(settings.baselineBlock);
            for (int k = 0; k < K; k++)
            {
                // 縮小したら、目安の画質も同じ縮小率で測る (大きさは縮小しない元画像のもの)
                r.baselinePsnr[k] = BaselinePsnr(src[k], W, H, fmt, settings.compressionQuality, out long dist, out var bc, r.downscale, settings.downscaleMethod);
                (r.baselineSpotRatio[k], r.baselineBandRatio[k]) = BaselineSpots(src[k], W, H, fmt, settings.compressionQuality, r.downscale, settings.downscaleMethod);
                if (r.downscale < 0.999f) dist = FullSizeDistBytes(src[k], W, H, settings);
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
        internal static float[] ToRgb(Color32[] px)
        {
            var o = new float[px.Length * 3];
            for (int i = 0; i < px.Length; i++) (o[i * 3], o[i * 3 + 1], o[i * 3 + 2]) = (px[i].r / 255f, px[i].g / 255f, px[i].b / 255f);
            return o;
        }

        internal static float[] ToAlpha(Color32[] px)
        {
            var o = new float[px.Length];
            for (int i = 0; i < px.Length; i++) o[i] = px[i].a / 255f;
            return o;
        }

        /// <summary>画素ごとに、M なら a、そうでなければ b (不透明な絵だけなら null のまま)。</summary>
        static float[] Choose(bool[] M, float[] a, float[] b) => a == null ? null : M.Select((v, i) => v ? a[i] : b[i]).ToArray();

        /// <summary>地図を解くときの画素の重み: 専用のブロックの中は 0、ほかは 2 枚の不透明度の小さい方 (null = 不透明)。</summary>
        internal static float[] FitWeight(bool[] skip, float[] a, float[] b)
        {
            var w = new float[skip.Length];
            for (int i = 0; i < w.Length; i++) w[i] = skip[i] ? 0f : a == null ? 1f : Math.Min(a[i], b[i]);
            return w;
        }

        /// <summary>
        /// 基準の絵を描く範囲と、描く色違い (0 = 全部)。専用のブロックは基準の絵に重ねて描くので、透ける所のある専用のブロックの下は、
        /// その色違いでは描かない。同じ色違いで描くブロックは、横・縦につなげて 1 つの範囲にする。
        /// </summary>
        static List<(RectInt area, long mask)> BaseAreas(bool[][] own, Color32[][] src, int baseK, bool alpha, int B, int gx, int gy, int W, int H)
        {
            int K = src.Length;
            long all = (1L << K) - 1;
            var res = new List<(RectInt area, long mask)>();
            if (!alpha)
            {
                res.Add((new RectInt(0, 0, W, H), 0));
                return res;
            }

            var masks = new long[gx * gy];
            Parallel.For(0, gx * gy, b =>
            {
                int x0 = b % gx * B, y0 = b / gx * B, x1 = Math.Min(W, x0 + B), y1 = Math.Min(H, y0 + B);
                long hide = 0;
                for (int k = 0; k < K; k++)
                {
                    if (k == baseK || !own[k][b]) continue;
                    bool clear = false;
                    for (int y = y0; y < y1 && !clear; y++)
                        for (int x = x0; x < x1 && !clear; x++) clear = src[k][y * W + x].a < 255;
                    if (clear) hide |= 1L << k;
                }

                masks[b] = hide == 0 ? 0 : all & ~hide;
            });
            for (int by = 0; by < gy; by++)
                for (int bx = 0, e; bx < gx; bx = e)
                {
                    long mask = masks[by * gx + bx];
                    for (e = bx + 1; e < gx && masks[by * gx + e] == mask;) e++;
                    int x = bx * B, w = Math.Min(W, e * B) - x, y = by * B, h = Math.Min(H, y + B) - y;
                    int up = res.FindIndex(r => r.mask == mask && r.area.x == x && r.area.width == w && r.area.yMax == y);
                    if (up >= 0) res[up] = (new RectInt(x, res[up].area.y, w, res[up].area.height + h), mask);
                    else res.Add((new RectInt(x, y, w, h), mask));
                }

            return res;
        }

        /// <summary>乗算済みの RGBA にする (a = 不透明度。null = 不透明)。</summary>
        static float[] ToRgba(float[] rgb, float[] a)
        {
            int n = rgb.Length / 3;
            var o = new float[n * 4];
            for (int i = 0; i < n; i++)
            {
                float v = a == null ? 1f : a[i];
                (o[i * 4], o[i * 4 + 1], o[i * 4 + 2], o[i * 4 + 3]) = (rgb[i * 3] * v, rgb[i * 3 + 1] * v, rgb[i * 3 + 2] * v, v);
            }

            return o;
        }

        /// <summary>色を平均で小さくする。a (不透明度) があれば、その重みで色を平均し、不透明度も小さくする (oa)。</summary>
        internal static float[] Shrink(float[] p, float[] a, int W, int H, int w, int h, out float[] oa)
        {
            var o = new float[w * h * 3];
            var small = oa = a == null ? null : new float[w * h];
            Parallel.For(0, h, y =>
            {
                int y0 = y * H / h, y1 = Math.Max(y0 + 1, (y + 1) * H / h);
                for (int x = 0; x < w; x++)
                {
                    int x0 = x * W / w, x1 = Math.Max(x0 + 1, (x + 1) * W / w);
                    float r = 0, g = 0, b = 0, s = 0;
                    for (int yy = y0; yy < y1; yy++)
                        for (int xx = x0; xx < x1; xx++)
                        {
                            int i = (yy * W + xx) * 3;
                            float v = a == null ? 1f : a[i / 3];
                            r += p[i] * v;
                            g += p[i + 1] * v;
                            b += p[i + 2] * v;
                            s += v;
                        }

                    float n = 1f / ((y1 - y0) * (x1 - x0));
                    int q = (y * w + x) * 3;
                    if (small != null)
                    {
                        small[q / 3] = s * n;
                        n = s > 0 ? 1f / s : 0f;
                    }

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

        // ------------------------------------------------------------------ カラーシフト区画
        /// <summary>
        /// 地図を最小二乗で解く: T ≈ A + ずれ (色ごと) + (倍率 − 1) (3 色共通) × (A − 0.5)。ずれ・倍率は格子の点の値のバイリニア。
        /// 描いた絵そのものの誤差を最小にする (点ごとに別々に合わせると、点の間を混ぜたときの分だけずれる)。
        /// となりの点との差に弱い重みを付け、使う画素の無い所 (専用のブロック) はまわりとなめらかにつなぐ。
        /// 倍率を色ごとに持つより、その分だけ点を細かくした方が、同じ大きさで元画像に近い (描くときの読み込みも 1 回で済む)。
        /// white なら、白さ (R・G・B の最小 − 1) に掛ける係数 (色ごと) も足す: T ≈ … + 係数 × 白さ。白い柄を残して地の色相だけを変えられる。
        /// このとき、中間の明るさ (3 色共通) × 4 l (1 − l) (l = 明るさ) も足す。ガンマを変えたような明暗の変化を表せて、2 枚目の地図の A に入るので容量は増えない。
        /// 戻り値は 8 ビットにした地図 (nx × ny、RGB = ずれ、A = 倍率。white なら、続けて同じ大きさの RGB = 白さの係数、A = 中間の明るさ)。
        /// </summary>
        internal static Color32[] FitMap(float[] A, float[] T, float[] weight, int W, int H, int nx, int ny, bool white, float smooth = MapSmooth)
        {
            int n = nx * ny;
            float Smooth = smooth;
            const float Ridge = 1e-3f;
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

            // 正規方程式: 点 p と、まわり 9 点 (dy + 1) * 3 + dx + 1 ごとに 14 の係数 (Σw、Σw a'r、Σw a'g、Σw a'b、Σw |a'|²、Σw s、Σw s²、Σw s a'r、Σw s a'g、Σw s a'b。a' = A − 基準 (0.5。white なら 1)、s = 白さ。続けて Σw h、Σw h (a'r + a'g + a'b)、Σ3w h²、Σw s h。h = 4 l (1 − l))
            const int S = 14, U = 8;
            float mid = white ? 1f : 0.5f;
            var m = new float[n * 9 * S];
            var rhs = new float[n * U]; // 点ごとに (ずれ r, g, b, 倍率, 白さの係数 r, g, b, 中間の明るさ)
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
                            float ar = A[i] - mid, ag = A[i + 1] - mid, ab = A[i + 2] - mid, sq = ar * ar + ag * ag + ab * ab, fx = xf[x];
                            float tr = T[i] - A[i], tg = T[i + 1] - A[i + 1], tb = T[i + 2] - A[i + 2], tw = tr * ar + tg * ag + tb * ab;
                            float s = white ? Math.Min(A[i], Math.Min(A[i + 1], A[i + 2])) - 1f : 0f, h = 0f;
                            if (white)
                            {
                                h = Luma(A[i], A[i + 1], A[i + 2]);
                                h = 4f * h * (1f - h);
                            }

                            (ww[0], ww[1], ww[2], ww[3]) = ((1 - fx) * (1 - fy), fx * (1 - fy), (1 - fx) * fy, fx * fy);
                            for (int j = 0; j < 4; j++)
                            {
                                float wj = w * ww[j];
                                int jx = j & 1, jy = j >> 1, nj = p + jy * nx + jx;
                                int nu = nj * U;
                                rhs[nu] += wj * tr;
                                rhs[nu + 1] += wj * tg;
                                rhs[nu + 2] += wj * tb;
                                rhs[nu + 3] += wj * tw;
                                rhs[nu + 4] += wj * tr * s;
                                rhs[nu + 5] += wj * tg * s;
                                rhs[nu + 6] += wj * tb * s;
                                rhs[nu + 7] += wj * (tr + tg + tb) * h;
                                for (int q = 0; q < 4; q++)
                                {
                                    float v = wj * ww[q];
                                    int e = (nj * 9 + ((q >> 1) - jy + 1) * 3 + (q & 1) - jx + 1) * S;
                                    m[e] += v;
                                    m[e + 1] += v * ar;
                                    m[e + 2] += v * ag;
                                    m[e + 3] += v * ab;
                                    m[e + 4] += v * sq;
                                    if (!white) continue;
                                    float vs = v * s;
                                    m[e + 5] += vs;
                                    m[e + 6] += vs * s;
                                    m[e + 7] += vs * ar;
                                    m[e + 8] += vs * ag;
                                    m[e + 9] += vs * ab;
                                    m[e + 10] += v * h;
                                    m[e + 11] += v * h * (ar + ag + ab);
                                    m[e + 12] += v * h * h * 3f;
                                    m[e + 13] += vs * h;
                                }
                            }
                        }
                    }
                });
            }

            // 8n 個の未知数を、前処理つき共役勾配法で解く (white でなければ、白さの係数と中間の明るさは 0 のまま)
            void Mul(float[] u, float[] o) => Parallel.For(0, ny, y =>
            {
                for (int x = 0; x < nx; x++)
                {
                    int p = y * nx + x, pu = p * U;
                    float r = Ridge * u[pu], g = Ridge * u[pu + 1], b = Ridge * u[pu + 2], k = Ridge * u[pu + 3];
                    float sr = Ridge * u[pu + 4], sg = Ridge * u[pu + 5], sb = Ridge * u[pu + 6], t = Ridge * u[pu + 7];
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if ((uint)(x + dx) >= (uint)nx || (uint)(y + dy) >= (uint)ny) continue;
                            int q = (p + dy * nx + dx) * U, e = (p * 9 + (dy + 1) * 3 + dx + 1) * S;
                            float ur = u[q], ug = u[q + 1], ub = u[q + 2], uk = u[q + 3];
                            r += m[e] * ur + m[e + 1] * uk;
                            g += m[e] * ug + m[e + 2] * uk;
                            b += m[e] * ub + m[e + 3] * uk;
                            k += m[e + 1] * ur + m[e + 2] * ug + m[e + 3] * ub + m[e + 4] * uk;
                            bool next = dx * dx + dy * dy == 1;
                            if (next)
                            {
                                r += Smooth * (u[pu] - ur);
                                g += Smooth * (u[pu + 1] - ug);
                                b += Smooth * (u[pu + 2] - ub);
                                k += Smooth * (u[pu + 3] - uk);
                            }

                            if (!white) continue;
                            float vr = u[q + 4], vg = u[q + 5], vb = u[q + 6], vt = u[q + 7];
                            r += m[e + 5] * vr + m[e + 10] * vt;
                            g += m[e + 5] * vg + m[e + 10] * vt;
                            b += m[e + 5] * vb + m[e + 10] * vt;
                            k += m[e + 7] * vr + m[e + 8] * vg + m[e + 9] * vb + m[e + 11] * vt;
                            sr += m[e + 5] * ur + m[e + 6] * vr + m[e + 7] * uk + m[e + 13] * vt;
                            sg += m[e + 5] * ug + m[e + 6] * vg + m[e + 8] * uk + m[e + 13] * vt;
                            sb += m[e + 5] * ub + m[e + 6] * vb + m[e + 9] * uk + m[e + 13] * vt;
                            t += m[e + 10] * (ur + ug + ub) + m[e + 11] * uk + m[e + 12] * vt + m[e + 13] * (vr + vg + vb);
                            if (!next) continue;
                            sr += Smooth * (u[pu + 4] - vr);
                            sg += Smooth * (u[pu + 5] - vg);
                            sb += Smooth * (u[pu + 6] - vb);
                            t += Smooth * (u[pu + 7] - vt);
                        }

                    (o[pu], o[pu + 1], o[pu + 2], o[pu + 3], o[pu + 4], o[pu + 5], o[pu + 6], o[pu + 7]) = (r, g, b, k, sr, sg, sb, t);
                }
            });

            float[] X = new float[n * U], R = (float[])rhs.Clone(), Z = new float[n * U], P = new float[n * U], Q = new float[n * U];
            void KeepOffsets(float[] v)
            {
                for (int i = 0; i < v.Length; i++) if (i % U >= 3) v[i] = 0;
            }

            // offsetsOnly = 倍率と白さの係数は X のまま動かさず、ずれだけを解く
            void Solve(bool offsetsOnly)
            {
                double rz = 0, first = 0;
                for (int it = 0; it < 500; it++)
                {
                    // 前処理: 点ごとの 8 × 8 を解く。色ごとの (ずれ, 白さの係数) の 2 × 2 を先に消して、倍率と中間の明るさの 2 × 2 を求める
                    double nz = 0;
                    for (int p = 0; p < n; p++)
                    {
                        int x = p % nx, y = p / nx, e = (p * 9 + 4) * S, o = p * U;
                        float reg = Ridge + Smooth * ((x > 0 ? 1 : 0) + (x < nx - 1 ? 1 : 0) + (y > 0 ? 1 : 0) + (y < ny - 1 ? 1 : 0));
                        if (offsetsOnly)
                        {
                            for (int c = 0; c < 3; c++)
                            {
                                Z[o + c] = R[o + c] / (m[e] + reg);
                                nz += (double)R[o + c] * Z[o + c];
                            }

                            continue;
                        }

                        // 2 × 2 の逆行列 (i00, i01, i11)
                        double d00 = m[e] + reg, d01 = m[e + 5], d11 = m[e + 6] + reg, det = 1.0 / Math.Max(1e-12, d00 * d11 - d01 * d01);
                        double i00 = d11 * det, i01 = -d01 * det, i11 = d00 * det, num = R[o + 3], den = m[e + 4] + reg;
                        double tn = m[e + 10], ts = m[e + 13], numT = R[o + 7], denT = m[e + 12] + reg, mix = m[e + 11];
                        double ta = i00 * tn + i01 * ts, tb = i01 * tn + i11 * ts;
                        for (int c = 0; c < 3; c++)
                        {
                            double a = m[e + 1 + c], s = m[e + 7 + c], za = i00 * a + i01 * s, zs = i01 * a + i11 * s;
                            num -= za * R[o + c] + zs * R[o + 4 + c];
                            den -= za * a + zs * s;
                            numT -= ta * R[o + c] + tb * R[o + 4 + c];
                            denT -= ta * tn + tb * ts;
                            mix -= za * tn + zs * ts;
                        }

                        double dt = Math.Max(1e-12, den * denT - mix * mix), k = (num * denT - mix * numT) / dt, t = (numT * den - mix * num) / dt;
                        Z[o + 3] = (float)k;
                        Z[o + 7] = (float)t;
                        for (int c = 0; c < 3; c++)
                        {
                            double a = R[o + c] - m[e + 1 + c] * k - tn * t, s = R[o + 4 + c] - m[e + 7 + c] * k - ts * t;
                            Z[o + c] = (float)(i00 * a + i01 * s);
                            Z[o + 4 + c] = (float)(i01 * a + i11 * s);
                        }

                        for (int c = 0; c < U; c++) nz += (double)R[o + c] * Z[o + c];
                    }

                    if (it == 0) first = nz;
                    if (nz <= first * 1e-8 || nz <= 1e-20) break;
                    float beta = it == 0 ? 0 : (float)(nz / rz);
                    rz = nz;
                    for (int i = 0; i < P.Length; i++) P[i] = Z[i] + beta * P[i];
                    Mul(P, Q);
                    if (offsetsOnly) KeepOffsets(Q);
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
            }

            Solve(false);
            byte B8(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(128f + v * 127f), 1, 255);
            float Round(float v, float range) => (B8(v / range) - 128) / 127f * range;
            // 先に倍率・白さの係数・中間の明るさを 8 ビットに丸め、その分をずれで直してから、ずれを丸める (まとめて丸めると誤差が重なり、平らな所に 2〜3 / 255 のむらが出る)
            for (int i = 0; i < X.Length; i++) X[i] = i % U >= 3 ? Round(X[i], i % U == 7 ? 1f : 2f) : 0;
            Mul(X, Q);
            for (int i = 0; i < R.Length; i++) R[i] = rhs[i] - Q[i];
            KeepOffsets(R);
            Array.Clear(P, 0, P.Length);
            Array.Clear(Z, 0, Z.Length);
            Solve(true);

            var map = new Color32[white ? n * 2 : n];
            for (int p = 0; p < n; p++)
            {
                int o = p * U;
                map[p] = new Color32(B8(X[o]), B8(X[o + 1]), B8(X[o + 2]), B8(X[o + 3] / 2f));
                if (white) map[n + p] = new Color32(B8(X[o + 4] / 2), B8(X[o + 5] / 2), B8(X[o + 6] / 2), B8(X[o + 7]));
            }

            return map;
        }

        /// <summary>点の間隔 (画素) から、横・縦の点の数。</summary>
        internal static (int nx, int ny) MapNodes(int W, int H, float cell) => (Math.Max(2, Mathf.RoundToInt(W / cell) + 1), Math.Max(2, Mathf.RoundToInt(H / cell) + 1));

        /// <summary>点の数でなく、点の間隔で指定する FitMap。</summary>
        internal static Color32[] FitMap(float[] A, float[] T, float[] weight, int W, int H, float cell, bool white, out int nx, out int ny, float smooth = MapSmooth)
        {
            (nx, ny) = MapNodes(W, H, cell);
            return FitMap(A, T, weight, W, H, nx, ny, white, smooth);
        }

        /// <summary>地図 1 枚 (FitMap の結果) を基準の絵に当てる。</summary>
        internal static float[] Predict(Color32[] map, int nx, int ny, float[] A, int W, int H)
        {
            var P = new float[A.Length];
            int white = map.Length > nx * ny ? nx * ny : 0;
            Parallel.For(0, H, y =>
            {
                for (int x = 0; x < W; x++)
                {
                    int o = (y * W + x) * 3;
                    float r = A[o] * 255f, g = A[o + 1] * 255f, b = A[o + 2] * 255f;
                    SharedMap.Apply(map, nx, nx, ny, 0, x + 0.5f, y + 0.5f, W, H, ref r, ref g, ref b, white);
                    (P[o], P[o + 1], P[o + 2]) = (r / 255f, g / 255f, b / 255f);
                }
            });
            return P;
        }

        /// <summary>
        /// 専用のブロック (M) の中を元画像 T にし、縁の色が外側 (地図で描いた絵 P) へなめらかにつながるように補正する。
        /// 補正は、縁のすぐ外での差 P − T を内側へ広げたもの (∇²u = u / L²) で、縁から L 画素ほどで消える。細かい絵柄は変わらない。
        /// aP・aT = 不透明度 (null = 不透明)。透明な所の色は意味が無いので、補正を伝えるのに使わない。
        /// </summary>
        static float[] Membrane(float[] P, float[] T, bool[] M, int W, int H, float[] aP, float[] aT)
        {
            bool[] use = aP == null ? null : M.Select((v, i) => v ? aT[i] > 0 : aP[i] >= 0.5f && aT[i] >= 0.5f).ToArray();
            var R = (float[])P.Clone();
            var list = new[] { new List<int>(), new List<int>() }; // 市松の 2 組 (同じ組の画素は並列に更新できる)
            for (int i = 0; i < M.Length; i++)
                if (M[i])
                {
                    if (use == null || use[i]) list[(i % W + i / W) & 1].Add(i);
                    else for (int c = 0; c < 3; c++) R[i * 3 + c] = T[i * 3 + c];
                }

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
                            bool l = x > 0 && (use == null || use[i - 1]), r = x < W - 1 && (use == null || use[i + 1]);
                            bool d = y > 0 && (use == null || use[i - W]), t = y < H - 1 && (use == null || use[i + W]);
                            float n = (l ? 1 : 0) + (r ? 1 : 0) + (d ? 1 : 0) + (t ? 1 : 0), inv = 1f / (n + K0);
                            for (int c = 0; c < 3; c++)
                            {
                                float s = 0;
                                if (l) s += u[o - 3 + c];
                                if (r) s += u[o + 3 + c];
                                if (d) s += u[o - W * 3 + c];
                                if (t) s += u[o + W * 3 + c];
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
