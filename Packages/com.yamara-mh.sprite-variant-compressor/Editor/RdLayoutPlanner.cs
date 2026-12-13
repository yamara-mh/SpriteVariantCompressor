using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using DL = SpriteVariantCompressor.Editor.SpriteVariantBuilder.DiceLayout;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 区間の並べ方「容量と画質の損得で決める」(並べ方の方式 = RateDistortion。Sprite Variant Compressor Next で試して取り入れたもの)。
    /// <para>
    /// 画像をブロック (帯の高さ × 同じ幅) に分け、ブロックごとに「そのまま・縮小 (縦横別々に 1/2〜1/8)・共有 (ほかのブロックを
    /// そのまま・反転・180° 回転して指す)」の候補を作る。どの候補も「画質の目安」1 つ (ブロックの画素の色の差 ΔE の平均が目安以下、
    /// 最大が目安 × 倍率以下) で判定する。そのうえで帯ごとに、LZ4 で圧縮したあとの大きさ (インデックス + 四角形) が一番小さくなる
    /// 組み合わせを動的計画法で選ぶ (となりと同じ種類なら 1 つの四角形にまとまる)。
    /// </para>
    /// <para>描画・インポート・パレット・インデックスのテクセルの計算は Sprite Variant Compressor のものをそのまま使う。</para>
    /// </summary>
    internal static class RdLayoutPlanner
    {
        internal sealed class Options
        {
            public const float DefaultQuality = 0.3f, DefaultVramWeight = 0.5f, DefaultMagnifyFactor = 1.5f, DefaultMagnifyLambda = 0.02f;
            /// <summary>画質の目安 (ΔE): 縮小・共有したブロックの、画素ごとの色の差がこれ以下なら許す。</summary>
            public float quality = DefaultQuality;
            /// <summary>損得での、圧縮前の大きさ (VRAM・メモリ) の重み (0〜1)。残りは LZ4 後の大きさ (配布サイズ)。</summary>
            public float vramWeight = DefaultVramWeight;
            /// <summary>拡大記録の倍率 (1.1〜2)。</summary>
            public float magnifyFactor = DefaultMagnifyFactor;
            /// <summary>拡大記録する (一度作って描き戻し、ブロックごとの誤差から選んで作り直す。時間は約 2 倍)。</summary>
            public bool magnify = true;
            /// <summary>拡大記録の基準: 誤差の減り (乗算済み RGBA の 2 乗の和) が、増えるバイト数 × これ以上なら拡大する。小さいほど拡大する。</summary>
            public float magnifyLambda = DefaultMagnifyLambda;

            /// <summary>ビルド設定から (LZ4 で損得を判断しないなら、圧縮前の大きさだけを見る)。</summary>
            public static Options FromSettings(SpriteVariantBuildSettings s) => new Options
            {
                quality = s.layoutDeltaE, vramWeight = s.lz4AwareCost ? DefaultVramWeight : 1f, magnifyFactor = s.magnifyFactor,
                magnify = s.magnifyComplexAreas, magnifyLambda = s.magnifyLambda,
            };
        }

        /// <summary>null 以外なら、ビルド設定の代わりにこれを使う (Sprite Variant Compressor Next の比べる用)。</summary>
        internal static Options OptionsOverride;

        internal static Options OptionsFor(SpriteVariantBuildSettings s) => OptionsOverride ?? Options.FromSettings(s);

        // 損得の見積もり (Sprite Variant Compressor と同じ値): 四角形 1 つ = 172 B、LZ4 で頂点は約 55 %、ASTC は約 85 %、単色のブロックはほぼ消える
        /// <summary>拡大記録で減る誤差の割合の見積もり: 2 倍で 70 % (実測で、誤差の大きいブロックは 65〜77 % 減る)。増えるテクセルの割合に比例させる。</summary>
        static double MagnifyReduce(double m) => 0.7 * (1 - 1 / (m * m)) / 0.75;

        const double QuadBytes = 172, Lz4Quad = 0.55, Lz4Index = 0.85, Lz4Flat = 0.05;
        static readonly int[] Orients = { 0, 4, 6, 2 }; // そのまま・左右反転・上下反転・180°

        sealed class Tile
        {
            public int x, y, w, h;
            public bool full, flat, special;
            public int smask; // 色違いごとのブロックにする色違い (ビット。special のとき)
            public ulong sig;
            public int kind = -1; // 0 = そのまま、1 = 縮小、2 = 共有
            public int dxi = 3, dyi = 3; // 縮小の解像度 (Densities の添え字)
            public int src = -1, t; // 共有: 元のブロックと向き
            public int seg; // 帯の中のつながった並びの番号
            public int mag; // 拡大記録 (ビット: 1 = 横、2 = 縦。テクセルは MagT / B 倍)
        }

        /// <summary>
        /// 拡大記録を決めるための、実際に作った結果 (ビルドが渡す)。描画結果は作業用の画像の座標 (色違いごと)。
        /// </summary>
        internal sealed class Feedback
        {
            /// <summary>ブロックの境目の位置を固定する (1 回目に選んだもの)。</summary>
            public (int gx, int gy, bool mir)? grid;
            /// <summary>拡大記録なしで作った描画結果 (2 回目に、ブロックごとの誤差を測る)。</summary>
            public Color32[][] recNone;
            /// <summary>1 回目の、ブロックの誤差を数える先 (そのまま = 自分、共有 = 元、ほか = −1)。</summary>
            public int[] owner, lastOwner;
            /// <summary>選んだ境目の位置 (Plan が書く)。</summary>
            public (int gx, int gy, bool mir) chosen;
            public int magnified;
        }

        internal static Feedback CurrentFeedback; // エディターのビルドは 1 つずつ動く

        /// <summary>
        /// 拡大記録ありなら 2 回作る: 1) 拡大なしで作って描き戻し、ブロックごとの誤差を測る、2) 誤差の減りの見積もり ÷ 増える容量が
        /// 基準以上のブロックを拡大して作り直す (ブロックの境目の位置は 1 回目と同じ)。
        /// </summary>
        internal static SvcSetData BuildWithMagnify(SpriteVariantBuildSettings settings, Func<SvcSetData> build)
        {
            if (settings.layoutMethod != SVCLayoutMethod.RateDistortion || !OptionsFor(settings).magnify || settings.diceBlockSize < 0 ||
                settings.meshType == SVCMeshType.FullRect || settings.HasBase || CurrentFeedback != null)
                return build();
            var fb = new Feedback();
            CurrentFeedback = fb;
            try
            {
                var d0 = build();
                if (d0 == null || !d0.IsDiced || fb.owner == null) return d0;
                fb.grid = fb.chosen;
                fb.recNone = RenderWork(d0);
                return build();
            }
            finally
            {
                CurrentFeedback = null;
            }
        }

        /// <summary>作った結果を、色違いごとに作業用の画像の座標で描く (シェーダーと同じ計算)。</summary>
        static Color32[][] RenderWork(SvcSetData data)
        {
            var r = data.report;
            var ir = r.indexRect;
            int K = data.VariantCount;
            var res = new Color32[K][];
            for (int k = 0; k < K; k++)
            {
                var img = SVCInspectorGUI.RenderVariant(data, k, 1, out int W, out int H);
                if (img == null) continue;
                int ox = r.alignOffsets != null && r.alignOffsets.Length >= k * 2 + 2 ? r.alignOffsets[k * 2] : 0;
                int oy = r.alignOffsets != null && r.alignOffsets.Length >= k * 2 + 2 ? r.alignOffsets[k * 2 + 1] : 0;
                var wk = new Color32[ir.width * ir.height];
                for (int wy = 0; wy < ir.height; wy++)
                    for (int wx = 0; wx < ir.width; wx++)
                    {
                        // 作業用の画像の画素 (wx, wy) = 元画像の (wx − ox + ir.x, wy − oy + ir.y)
                        int x = wx - ox + ir.x, y = wy - oy + ir.y;
                        if (x < 0 || y < 0 || x >= W || y >= H) continue;
                        wk[wy * ir.width + wx] = img[y * W + x];
                    }

                res[k] = wk;
            }

            return res;
        }

        struct Cand
        {
            public int kind, dxi, dyi, src, t;
            public int mag;
            public double cost;
        }

        internal static DL Plan(SpriteVariantBuilder.LayoutRequest req, Options opt)
        {
            var s = req.settings;
            if (s.diceBlockSize < 0) return null; // 詰めない設定は今まで通り
            int fb = Math.Max(1, req.formatBlock);
            int B = DL.CellSize(s.diceBlockSize > 0 ? s.diceBlockSize : 16, fb) - DL.Pad;
            int w = req.width, h = req.height;

            // ブロックの境目の位置の候補: 線対称に合わせたもの + だいたいの容量で上位のもの + (0, 0)。実際に作って一番安いもの
            var trials = new List<(int gx, int gy, bool mir)>();
            var fbk = CurrentFeedback;
            if (fbk?.grid != null) trials.Add(fbk.grid.Value);
            else
            {
            bool hasMirror = req.mirrorX >= 0 || req.mirrorY >= 0;
            if (hasMirror) trials.Add((0, 0, true));
            var pm = DL.Premultiplied(req.work, w, h);
            var any = DL.Occupancy(req.work, w, h);
            foreach (var r in DL.RankOffsets(pm, any, w, h, B, fb, req.bitsPerPixel, true, s.ReuseTolRms, -1, -1, 1f, true).Take(3))
                if (!trials.Contains((r.gx, r.gy, false))) trials.Add((r.gx, r.gy, false));
            if (!trials.Contains((0, 0, false))) trials.Add((0, 0, false));
            }

            DL best = null;
            double bestCost = double.MaxValue;
            var notes = new List<string>();
            var log = req.log;
            req.log = null;
            System.Text.StringBuilder bestLog = null;
            int[] bestOwner = null;
            foreach (var (gx, gy, mir) in trials)
            {
                var sb = new System.Text.StringBuilder();
                req.log = sb;
                var d = PlanAt(req, opt, gx, gy, mir, out double cost);
                notes.Add($"{(mir ? "mirror" : $"{gx},{gy}")} {cost:F0}");
                if (d != null && cost < bestCost)
                {
                    bestCost = cost;
                    best = d;
                    bestLog = sb;
                    if (fbk != null)
                    {
                        fbk.chosen = (gx, gy, mir);
                        bestOwner = fbk.lastOwner;
                    }
                }
            }

            req.log = log;
            if (fbk != null && fbk.owner == null) fbk.owner = bestOwner; // 1 回目の並べ方 (2 回目の拡大記録で使う)
            if (log != null && bestLog != null) log.Append(bestLog).AppendLine($"  rd grid trials: {string.Join(", ", notes)}");
            return best;
        }

        static DL PlanAt(SpriteVariantBuilder.LayoutRequest req, Options opt, int gx0, int gy0, bool useMirror, out double totalCost)
        {
            totalCost = double.MaxValue;
            var s = req.settings;
            var work = req.work;
            int K = work.Length, w = req.width, h = req.height;
            int fb = Math.Max(1, req.formatBlock);
            int B = DL.CellSize(s.diceBlockSize > 0 ? s.diceBlockSize : 16, fb) - DL.Pad;
            double bytesPx = req.bitsPerPixel / 8.0;
            // 損得の重み: 圧縮前 (VRAM・メモリ) × vramWeight + LZ4 後 (配布サイズ) × (1 − vramWeight)
            double wRaw = Mathf.Clamp01(opt.vramWeight), wLz4 = 1 - wRaw;
            double quad = QuadBytes * (wRaw + wLz4 * Lz4Quad);
            bool point = s.filterMode == SVCFilter.Point;
            float T = Mathf.Max(0.1f, opt.quality);
            // 縮小の大きさ (縦横それぞれ): のりしろ込みで圧縮のブロックの倍数になるテクセルの数 (それ以外は切り上げで同じになる)。
            // 多いときはブロックの 3/4・1/2・1/4 に近い 3 つ。最後 (添え字 3) が等倍。拡大は「そのまま」の満たされたブロックを MagT テクセル四方に
            var Densities = ShrinkDensities(B, fb);
            int MagT = Math.Max(B + 1, (int)Math.Round(B * Mathf.Clamp(opt.magnifyFactor, 1.1f, 2f)));
            double magM = (double)MagT / B;

            // ---- 色: 色違いごとの Lab (乗算しない色) と不透明度、乗算済み RGBA
            var L = new float[K][];
            var Aa = new float[K][];
            var Bb = new float[K][];
            var Al = new float[K][];
            var Pm = new float[K][];
            var lin = new float[256];
            for (int i = 0; i < 256; i++)
            {
                float c = i / 255f;
                lin[i] = c <= 0.04045f ? c / 12.92f : Mathf.Pow((c + 0.055f) / 1.055f, 2.4f);
            }

            System.Threading.Tasks.Parallel.For(0, K, k =>
            {
                var src = work[k];
                int n = w * h;
                L[k] = new float[n];
                Aa[k] = new float[n];
                Bb[k] = new float[n];
                Al[k] = new float[n];
                Pm[k] = new float[n * 4];
                for (int i = 0; i < n; i++)
                {
                    var c = src[i];
                    float a = c.a / 255f;
                    Al[k][i] = a;
                    Pm[k][i * 4] = c.r / 255f * a;
                    Pm[k][i * 4 + 1] = c.g / 255f * a;
                    Pm[k][i * 4 + 2] = c.b / 255f * a;
                    Pm[k][i * 4 + 3] = a;
                    ToLab(lin[c.r], lin[c.g], lin[c.b], out L[k][i], out Aa[k][i], out Bb[k][i]);
                }
            });

            var opq = new bool[w * h];
            for (int i = 0; i < w * h; i++)
                for (int k = 0; k < K && !opq[i]; k++)
                    opq[i] = work[k][i].a > 0;

            // ---- ブロックに分ける (線対称なら、対称な位置どうしがちょうどブロックになるように境目をそろえる)
            int allMask = (1 << K) - 1;
            int A = useMirror ? req.mirrorX : -1;
            bool symGrid = A >= 0 && (A + 1) % 2 == 0;
            int center = symGrid ? (A + 1) / 2 : int.MaxValue;
            int gx = symGrid ? Mod(center, B) : Mod(gx0, B);
            // 上下の線対称: 帯の境目を縦の中心にそろえる (上下で対称な位置どうしが、ちょうどブロックになる)
            int Ay = useMirror ? req.mirrorY : -1;
            bool symGridY = Ay >= 0 && (Ay + 1) % 2 == 0;
            int centerY = symGridY ? (Ay + 1) / 2 : int.MaxValue;
            var bands = new List<(int y0, int h)>();
            for (int y0 = 0; y0 < h;)
            {
                int next = y0 + (B - Mod(y0 - (symGridY ? centerY : gy0), B));
                if (symGridY && y0 < centerY && next > centerY) next = centerY;
                next = Math.Min(next, h);
                bands.Add((y0, next - y0));
                y0 = next;
            }

            var tiles = new List<Tile>();
            var rows = new List<List<List<int>>>(); // 帯 → つながった並び → ブロック
            foreach (var (y0, bh) in bands)
            {
                int xmin = int.MaxValue, xmax = -1;
                for (int y = y0; y < y0 + bh; y++)
                    for (int x = 0; x < w; x++)
                        if (opq[y * w + x])
                        {
                            if (x < xmin) xmin = x;
                            if (x > xmax) xmax = x;
                        }

                var segs = new List<List<int>>();
                rows.Add(segs);
                if (xmax < 0) continue;
                int xs = Math.Max(0, xmin - 1), xe = Math.Min(w, xmax + 2);
                List<int> cur = null;
                for (int x = xs; x < xe;)
                {
                    int next = x + (B - Mod(x - gx, B));
                    if (symGrid && x < center && next > center) next = center;
                    next = Math.Min(next, xe);
                    var tl = new Tile { x = x, y = y0, w = next - x, h = bh };
                    bool any = false;
                    for (int y = Math.Max(0, y0 - 1); y < Math.Min(h, y0 + bh + 1) && !any; y++)
                        for (int xx = Math.Max(0, x - 1); xx < Math.Min(w, next + 1); xx++)
                            if (opq[y * w + xx])
                            {
                                any = true;
                                break;
                            }

                    // 中心で並びを分ける (左を先に決め、右は左を元にして共有できるように)
                    if (!any || (symGrid && x == center)) cur = null;
                    if (any)
                    {
                        tl.full = tl.w == B && tl.h == B;
                        tl.flat = IsFlat(work, w, tl);
                        tl.smask = SpecialMask(req.variantDiff, opq, w, tl);
                        tl.special = tl.smask != 0;
                        if (tl.full) tl.sig = Signature(L[0], Aa[0], Bb[0], Al[0], w, tl.x, tl.y, B, 0);
                        if (cur == null)
                        {
                            cur = new List<int>();
                            segs.Add(cur);
                        }

                        tl.seg = segs.Count - 1;
                        cur.Add(tiles.Count);
                        tiles.Add(tl);
                    }

                    x = next;
                }
            }

            // ---- 誤差の計算
            float TileShareErr(Tile d, Tile sTile, int t, float limitMean, float limitMax)
            {
                double sum = 0;
                int cnt = 0;
                // ブロックの中と、まわり 1px (バイリニアで混ざるつなぎ目。半分の重み) を比べる。誤差は 2 乗平均 (偏った大きな誤差を重く見る)
                for (int j = -1; j <= d.h; j++)
                    for (int i = -1; i <= d.w; i++)
                    {
                        bool ring = i < 0 || j < 0 || i >= d.w || j >= d.h;
                        DL.Xf(t, d.w, d.h, i, j, out int si, out int sj);
                        int px = d.x + i, py = d.y + j, qx = sTile.x + si, qy = sTile.y + sj;
                        if (px < 0 || py < 0 || px >= w || py >= h || qx < 0 || qy < 0 || qx >= w || qy >= h) continue;
                        int p = py * w + px, q = qy * w + qx;
                        if (!opq[p] && !opq[q]) continue;
                        float e = 0;
                        for (int k = 0; k < K; k++) e = Math.Max(e, De(L[k], Aa[k], Bb[k], Al[k], p, q));
                        if (ring) e *= 0.5f;
                        if (e > limitMax) return float.MaxValue;
                        if (ring) continue;
                        sum += (double)e * e;
                        cnt++;
                    }

                float rms = cnt > 0 ? (float)Math.Sqrt(sum / cnt) : 0;
                return rms <= limitMean ? rms : float.MaxValue;
            }

            float ShrinkErr(Tile tl, int mx, int my, float limitMean, float limitMax)
            {
                double sum = 0;
                int cnt = 0;
                var tex = new float[mx * my * 4];
                var px = point ? null : LsqAxis(tl.w, mx);
                var py = point ? null : LsqAxis(tl.h, my);
                for (int k = 0; k < K; k++)
                {
                    if (point) BoxDown(Pm[k], w, tl, mx, my, tex);
                    else LsqFit(Pm[k], w, tl, mx, my, px, py, tex);
                    for (int j = 0; j < tl.h; j++)
                        for (int i = 0; i < tl.w; i++)
                        {
                            int p = (tl.y + j) * w + tl.x + i;
                            if (!opq[p]) continue;
                            Sample(tex, mx, my, (i + 0.5f) * mx / tl.w - 0.5f, (j + 0.5f) * my / tl.h - 0.5f, point,
                                out float r, out float g, out float b, out float a);
                            float e = DeTo(L[k][p], Aa[k][p], Bb[k][p], Al[k][p], r, g, b, a, lin);
                            if (e > limitMax) return float.MaxValue;
                            sum += (double)e * e;
                            cnt++;
                        }
                }

                float rms = cnt > 0 ? (float)Math.Sqrt(sum / cnt) : 0;
                return rms <= limitMean ? rms : float.MaxValue;
            }

            // ---- 縮小の候補 (ブロックごとに、収まる一番小さい大きさ)。並列に前もって決める
            var shrinkBest = new (int dxi, int dyi)[tiles.Count];
            var shrinkOrder = new List<(int dxi, int dyi)>();
            for (int a = 0; a < Densities.Length; a++)
                for (int b2 = 0; b2 < Densities.Length; b2++)
                    if ((a != 3 || b2 != 3) && (a == 0 || Densities[a] != Densities[a - 1]) && (b2 == 0 || Densities[b2] != Densities[b2 - 1]))
                        shrinkOrder.Add((a, b2));
            System.Threading.Tasks.Parallel.For(0, tiles.Count, ti =>
            {
                var tl = tiles[ti];
                shrinkBest[ti] = (3, 3);
                if (tl.special) return;
                foreach (var (a, b2) in shrinkOrder.OrderBy(c => Math.Ceiling(tl.w * Densities[c.dxi]) * Math.Ceiling(tl.h * Densities[c.dyi])))
                {
                    int mx = Math.Max(1, (int)Math.Ceiling(tl.w * Densities[a])), my = Math.Max(1, (int)Math.Ceiling(tl.h * Densities[b2]));
                    if (mx >= tl.w && my >= tl.h) continue;
                    if (ShrinkErr(tl, mx, my, T, T) < float.MaxValue)
                    {
                        shrinkBest[ti] = (a, b2);
                        break;
                    }
                }
            });

            // ---- 共有の元の候補 (決まった「そのまま」のブロック)。見た目の要約 (4 分割の平均) が同じものを探す
            var bySig = new Dictionary<ulong, List<(int ti, int t)>>();
            var keepAt = new Dictionary<(int x, int y), int>();
            var keepEnd = new Dictionary<(int xEnd, int y), int>(); // 右端の位置から
            void Register(int ti)
            {
                var tl = tiles[ti];
                keepAt[(tl.x, tl.y)] = ti;
                keepEnd[(tl.x + tl.w, tl.y)] = ti;
                if (!tl.full || tl.special) return;
                foreach (int t in Orients)
                {
                    ulong sg = Signature(L[0], Aa[0], Bb[0], Al[0], w, tl.x, tl.y, B, t);
                    if (!bySig.TryGetValue(sg, out var list)) bySig[sg] = list = new List<(int, int)>();
                    if (list.Count < 64) list.Add((ti, t));
                }
            }

            // 共有の続き: 元の区間で、右へ進む (そのまま・上下反転) か左へ進む (左右反転・180°) となりのブロック
            bool Follows(Tile sa, Tile sb, int t) => sb.y == sa.y && (t == 0 || t == 6 ? sb.x == sa.x + sa.w : sb.x + sb.w == sa.x);
            int NextSrc(Tile ps, int t) => (t == 0 || t == 6 ? keepAt.TryGetValue((ps.x + ps.w, ps.y), out int a) : keepEnd.TryGetValue((ps.x, ps.y), out a)) ? a : -1;

            double CellCost(int texW, int texH, bool flat) =>
                (double)texW * DL.CellSize(texH, fb) * bytesPx * (wRaw + wLz4 * (flat ? Lz4Flat : Lz4Index));

            double RunStart(int kind, int th) => quad + (kind == 2 ? 0 : DL.Pad * (double)DL.CellSize(th, fb) * bytesPx);

            // ---- 帯ごと、並びごとに決める
            // ---- 拡大記録の得 (2 回目): 1 回目を描いた結果の、ブロックごとの誤差 × 減る割合。共有先の誤差は元のブロックの分
            var fbk = CurrentFeedback;
            double[] magGain = null, dirX = null, dirY = null;
            if (opt.magnify && fbk?.recNone != null && fbk.owner != null && fbk.owner.Length == tiles.Count)
            {
                magGain = new double[tiles.Count];
                double rho = MagnifyReduce(magM);
                for (int ti = 0; ti < tiles.Count; ti++)
                {
                    int ow = fbk.owner[ti];
                    if (ow < 0) continue;
                    var tl = tiles[ti];
                    double e = 0;
                    for (int k = 0; k < K && k < fbk.recNone.Length; k++)
                    {
                        var o = work[k];
                        var r0 = fbk.recNone[k];
                        if (r0 == null || r0.Length != w * h) continue;
                        for (int y = tl.y; y < tl.y + tl.h; y++)
                            for (int x = tl.x; x < tl.x + tl.w; x++)
                                e += Err2(o[y * w + x], r0[y * w + x]);
                    }

                    magGain[ow] += e * rho;
                }

                // 向きごとの細かさ (となりの画素との差の 2 乗の和): 横だけ・縦だけの拡大で減る誤差は、その向きの分とみなす
                dirX = new double[tiles.Count];
                dirY = new double[tiles.Count];
                for (int ti = 0; ti < tiles.Count; ti++)
                {
                    if (magGain[ti] <= 0) continue;
                    var tl = tiles[ti];
                    double ex = 0, ey = 0;
                    for (int k = 0; k < K; k++)
                    {
                        var o = work[k];
                        for (int y = tl.y; y < tl.y + tl.h; y++)
                            for (int x = tl.x; x < tl.x + tl.w; x++)
                            {
                                if (x + 1 < tl.x + tl.w) ex += Err2(o[y * w + x], o[y * w + x + 1]);
                                if (y + 1 < tl.y + tl.h) ey += Err2(o[y * w + x], o[(y + 1) * w + x]);
                            }
                    }

                    dirX[ti] = ex;
                    dirY[ti] = ey;
                }
            }

            // 誤差 (乗算済み RGBA の 2 乗の和) 1 を何バイトとみなすか
            double gainBytes = 1 / Math.Max(1e-6, opt.magnifyLambda);
            int nMag = 0;
            int nKeep = 0, nShrink = 0, nShare = 0;
            double planCost = 0;
            void Decide(List<int> seg)
            {
                if (seg.Count == 0) return;
                var cands = new List<Cand>[seg.Count];
                for (int n = 0; n < seg.Count; n++)
                {
                    var tl = tiles[seg[n]];
                    // 色違いごとのブロックは、共通のブロック + 色違いの数だけのブロックになる
                    int nPieces = tl.special ? Bits(tl.smask) + (Bits(allMask & ~tl.smask) > 0 ? 1 : 0) : 1;
                    var list = new List<Cand> { new Cand { kind = 0, dxi = 3, dyi = 3, src = tl.smask, cost = CellCost(tl.w, tl.h, tl.flat) * nPieces } };
                    // 拡大記録 (満たされたブロックだけ。得 = 誤差の減りをバイトに換算して引く)
                    if (magGain != null && tl.full && magGain[seg[n]] > 0)
                    {
                        // 縦横とも・横だけ・縦だけ (向きの細かさの割合で得を分ける)
                        double g = magGain[seg[n]], dx = dirX[seg[n]], dy = dirY[seg[n]];
                        double fx = dx + dy > 0 ? dx / (dx + dy) : 0.5;
                        list.Add(new Cand { kind = 0, dxi = 3, dyi = 3, src = tl.smask, mag = 3, cost = CellCost(MagT, MagT, tl.flat) * nPieces - g * gainBytes });
                        list.Add(new Cand { kind = 0, dxi = 3, dyi = 3, src = tl.smask, mag = 1, cost = CellCost(MagT, tl.h, tl.flat) * nPieces - g * fx * gainBytes });
                        list.Add(new Cand { kind = 0, dxi = 3, dyi = 3, src = tl.smask, mag = 2, cost = CellCost(tl.w, MagT, tl.flat) * nPieces - g * (1 - fx) * gainBytes });
                    }
                    var sb = shrinkBest[seg[n]];
                    if (s.shrinkSimpleAreas && (sb.dxi != 3 || sb.dyi != 3))
                    {
                        int mx = Math.Max(1, (int)Math.Ceiling(tl.w * Densities[sb.dxi])), my = Math.Max(1, (int)Math.Ceiling(tl.h * Densities[sb.dyi]));
                        list.Add(new Cand { kind = 1, dxi = sb.dxi, dyi = sb.dyi, src = -1, cost = CellCost(mx, my, tl.flat) });
                    }

                    // 共有 (端の欠けたブロックも、同じ大きさの相手なら)
                    if (!tl.special && s.reuseBlocks)
                    {
                        var tried = new HashSet<(int, int)>();
                        var found = new List<(int src, int t, float e)>();
                        void Try(int si, int t)
                        {
                            if (si < 0 || !tried.Add((si, t))) return;
                            var st = tiles[si];
                            if (st.w != tl.w || st.h != tl.h || st.kind != 0 || st.special) return;
                            float e = TileShareErr(tl, st, t, T, T);
                            if (e < float.MaxValue) found.Add((si, t, e));
                        }

                        // 線対称の相手 (左右反転)
                        int mxp = A - tl.x - tl.w + 1;
                        if (symGrid && tl.x >= center && keepAt.TryGetValue((mxp, tl.y), out int mp)) Try(mp, 4);
                        // 上下の線対称の相手 (上下反転)。左右も対称なら 180° の相手も
                        if (symGridY && tl.y >= centerY)
                        {
                            int my = Ay - tl.y - tl.h + 1;
                            if (keepAt.TryGetValue((tl.x, my), out int vp)) Try(vp, 6);
                            if (symGrid && keepAt.TryGetValue((mxp, my), out int rp)) Try(rp, 2);
                        }
                        // 見た目の要約が同じもの
                        if (tl.full && bySig.TryGetValue(tl.sig, out var sl))
                            foreach (var (si, t) in sl.Take(24))
                                Try(si, t);
                        foreach (var f in found.OrderBy(f => f.e).Take(3))
                            list.Add(new Cand { kind = 2, src = f.src, t = f.t, dxi = 3, dyi = 3, cost = 0 });
                    }

                    cands[n] = list;
                }

                // 左のブロックの共有の続き (元のとなり) も候補にする
                for (int n = 1; n < seg.Count; n++)
                {
                    var tl = tiles[seg[n]];
                    if (tl.special) continue;
                    foreach (var pc in cands[n - 1].Where(c => c.kind == 2).ToList())
                    {
                        var ps = tiles[pc.src];
                        int ns = NextSrc(ps, pc.t);
                        if (ns < 0) continue;
                        if (cands[n].Any(c => c.kind == 2 && c.src == ns && c.t == pc.t)) continue;
                        var st = tiles[ns];
                        if (st.w != tl.w || st.h != tl.h || st.kind != 0 || st.special) continue;
                        if (TileShareErr(tl, st, pc.t, T, T) < float.MaxValue)
                            cands[n].Add(new Cand { kind = 2, src = ns, t = pc.t, dxi = 3, dyi = 3, cost = 0 });
                    }
                }

                bool Continues(Cand a, Cand b)
                {
                    if (a.kind != b.kind) return false;
                    if (a.kind == 0) return a.src == b.src && a.mag == b.mag; // そのまま: src に色違いごとのブロックの印 (smask) を入れてある
                    if (a.kind == 1) return a.dxi == b.dxi && a.dyi == b.dyi;
                    if (a.t != b.t) return false;
                    var sa = tiles[a.src];
                    var sb = tiles[b.src];
                    return Follows(sa, sb, a.t) && sb.seg == sa.seg;
                }

                var best = new double[seg.Count][];
                var from = new int[seg.Count][];
                for (int n = 0; n < seg.Count; n++)
                {
                    best[n] = new double[cands[n].Count];
                    from[n] = new int[cands[n].Count];
                    for (int c = 0; c < cands[n].Count; c++)
                    {
                        var cc = cands[n][c];
                        int th = tiles[seg[n]].h;
                        double start = RunStart(cc.kind, cc.kind == 1 ? Math.Max(1, (int)Math.Ceiling(th * Densities[cc.dyi])) : (cc.mag & 2) != 0 ? MagT : th);
                        if (n == 0)
                        {
                            best[n][c] = cc.cost + start;
                            from[n][c] = -1;
                            continue;
                        }

                        best[n][c] = double.MaxValue;
                        for (int pcI = 0; pcI < cands[n - 1].Count; pcI++)
                        {
                            double v = best[n - 1][pcI] + cc.cost + (Continues(cands[n - 1][pcI], cc) ? 0 : start);
                            if (v < best[n][c])
                            {
                                best[n][c] = v;
                                from[n][c] = pcI;
                            }
                        }
                    }
                }

                planCost += best[seg.Count - 1].Min();
                int ci = Array.IndexOf(best[seg.Count - 1], best[seg.Count - 1].Min());
                for (int n = seg.Count - 1; n >= 0; n--)
                {
                    var cc = cands[n][ci];
                    var tl = tiles[seg[n]];
                    tl.kind = cc.kind;
                    tl.dxi = cc.dxi;
                    tl.dyi = cc.dyi;
                    tl.src = cc.kind == 0 ? -1 : cc.src;
                    tl.t = cc.t;
                    tl.mag = cc.mag;
                    if (cc.mag != 0) nMag++;
                    ci = from[n][ci];
                }

                foreach (int ti in seg)
                {
                    var tl = tiles[ti];
                    if (tl.kind == 0)
                    {
                        nKeep++;
                        Register(ti);
                    }
                    else if (tl.kind == 1) nShrink++;
                    else nShare++;
                }
            }

            foreach (var segs in rows)
            {
                // 線対称なら左 (中心より左) を先に決める
                foreach (var seg in segs.Where(sg => tiles[sg[0]].x < center)) Decide(seg);
                foreach (var seg in segs.Where(sg => tiles[sg[0]].x >= center)) Decide(seg);
            }

            // 次の回の拡大記録のために、ブロックの誤差を誰の分として数えるか (共有なら元のブロック) を残す
            if (fbk != null)
            {
                fbk.lastOwner = tiles.Select((tl, i) => tl.kind == 0 ? i : tl.kind == 2 ? tl.src : -1).ToArray();
                fbk.magnified = nMag;
            }

            // ---- 区間にまとめる: 同じ種類が続くところを 1 つの四角形に
            var pieces = new List<(int x0, int y0, int w, int h, int tw, int th)>();
            var pieceMask = new List<int>(); // 描く色違い (0 = 全部)
            var pieceOfTile = new int[tiles.Count];
            var shares = new List<(int x0, int y0, int w, int h, int srcTile0, int t)>(); // srcTile0 = 区間の左端に来る元のブロック
            for (int i = 0; i < pieceOfTile.Length; i++) pieceOfTile[i] = -1;
            foreach (var segs in rows)
                foreach (var seg in segs)
                {
                    int n = 0;
                    while (n < seg.Count)
                    {
                        var t0 = tiles[seg[n]];
                        int m = n + 1;
                        while (m < seg.Count)
                        {
                            var a = tiles[seg[m - 1]];
                            var b = tiles[seg[m]];
                            bool cont = b.kind == t0.kind && ((t0.kind == 0 && b.smask == t0.smask && b.mag == t0.mag) || (t0.kind == 1 && b.dxi == t0.dxi && b.dyi == t0.dyi) ||
                                                              (t0.kind == 2 && b.t == a.t && Follows(tiles[a.src], tiles[b.src], a.t) && tiles[b.src].seg == tiles[a.src].seg && tiles[b.src].mag == tiles[a.src].mag));
                            if (!cont) break;
                            m++;
                        }

                        int W = 0;
                        for (int k = n; k < m; k++) W += tiles[seg[k]].w;
                        if (t0.kind == 2)
                        {
                            // 元の範囲の左端: そのまま・上下反転なら先頭の元、左右反転・180° なら最後の元
                            int leftSrc = t0.t == 0 || t0.t == 6 ? tiles[seg[n]].src : tiles[seg[m - 1]].src;
                            shares.Add((t0.x, t0.y, W, t0.h, leftSrc, t0.t));
                        }
                        else
                        {
                            // 拡大は満たされたブロックだけなので、幅・高さはブロックの一辺の倍数 (テクセルは MagT ずつ)
                            int tw = t0.kind == 1 ? Texels(W, Densities[t0.dxi], fb) : (t0.mag & 1) != 0 ? W / B * MagT : W;
                            int th = t0.kind == 1 ? Texels(t0.h, Densities[t0.dyi], fb) : (t0.mag & 2) != 0 ? MagT : t0.h;
                            for (int k = n; k < m; k++) pieceOfTile[seg[k]] = pieces.Count;
                            if (t0.kind == 0 && t0.smask != 0)
                            {
                                // 色違いごとのブロック: 共通のブロック (その色違いを除く) と、色違いごとのブロック
                                int common = allMask & ~t0.smask;
                                if (common != 0)
                                {
                                    pieces.Add((t0.x, t0.y, W, t0.h, tw, th));
                                    pieceMask.Add(common);
                                }

                                for (int k = 0; k < K; k++)
                                    if ((t0.smask >> k & 1) != 0)
                                    {
                                        pieces.Add((t0.x, t0.y, W, t0.h, tw, th));
                                        pieceMask.Add(1 << k);
                                    }
                            }
                            else
                            {
                                pieces.Add((t0.x, t0.y, W, t0.h, tw, th));
                                pieceMask.Add(0);
                            }
                        }

                        n = m;
                    }
                }

            // ---- 縦にまとめる: すぐ上の帯の区間と横の範囲・色違いが同じ「そのまま」の区間は 1 つにする (四角形とのりしろが減り、
            // その区間を元にする共有も縦にまとめられる)
            {
                int pc = pieces.Count;
                var root = new int[pc];
                var endAt = new Dictionary<(int x0, int w, int mask, int yEnd), int>();
                for (int i = 0; i < pc; i++)
                {
                    root[i] = i;
                    var p = pieces[i];
                    // 等倍・拡大 (縦横それぞれ) だけ
                    int sx = p.tw == p.w ? 0 : (long)p.tw * B == (long)p.w * MagT ? 1 : -1;
                    int sy = p.th == p.h ? 0 : (long)p.th * B == (long)p.h * MagT ? 1 : -1;
                    if (sx < 0 || sy < 0) continue;
                    int sc = 1 + sx + 2 * sy;
                    var key = (p.x0, p.w * 8 + sc, pieceMask[i], p.y0);
                    if (endAt.TryGetValue(key, out int j))
                    {
                        var q = pieces[j];
                        pieces[j] = (q.x0, q.y0, q.w, q.h + p.h, q.tw, q.th + p.th);
                        root[i] = j;
                        endAt.Remove(key);
                    }

                    endAt[(p.x0, p.w * 8 + sc, pieceMask[i], p.y0 + p.h)] = root[i];
                }

                var newIndex = new int[pc];
                var np = new List<(int x0, int y0, int w, int h, int tw, int th)>();
                var nm = new List<int>();
                for (int i = 0; i < pc; i++)
                    if (root[i] == i)
                    {
                        newIndex[i] = np.Count;
                        np.Add(pieces[i]);
                        nm.Add(pieceMask[i]);
                    }

                for (int t = 0; t < pieceOfTile.Length; t++)
                    if (pieceOfTile[t] >= 0) pieceOfTile[t] = newIndex[root[pieceOfTile[t]]];
                pieces = np;
                pieceMask = nm;
            }

            // ---- 詰める (Sprite Variant Compressor と同じ MaxRects。幅と順をいくつか試して面積が一番小さいもの)
            var cells = pieces.Select(p => (w: DL.CellSize(p.tw, fb), h: DL.CellSize(p.th, fb))).ToList();
            long area = cells.Sum(c => (long)c.w * c.h);
            int maxW = cells.Count > 0 ? cells.Max(c => c.w) : fb;
            int bestAw = 0, bestAh = int.MaxValue;
            var bestX = new int[cells.Count];
            var bestY = new int[cells.Count];
            {
                var tx = new int[cells.Count];
                var ty = new int[cells.Count];
                long bestArea = long.MaxValue;
                foreach (int aw in new[] { 1.0, 1.1, 1.25, 1.45, 1.75 }
                             .Select(f => Math.Max(maxW, (int)Math.Ceiling(Math.Sqrt(Math.Max(1, area)) * f / fb) * fb)).Distinct())
                    for (int ord = 0; ord < 2; ord++)
                    {
                        int ah = DL.PackMaxRects(cells, aw, ord, tx, ty);
                        if (ah < 0) continue;
                        ah = Math.Max(fb, (ah + fb - 1) / fb * fb);
                        long ar = (long)aw * ah;
                        if (ar < bestArea || (ar == bestArea && aw + ah < bestAw + bestAh))
                        {
                            bestArea = ar;
                            bestAw = aw;
                            bestAh = ah;
                            Array.Copy(tx, bestX, tx.Length);
                            Array.Copy(ty, bestY, ty.Length);
                        }
                    }
            }

            // ---- 区間の並び (Sprite Variant Compressor の形式)
            const int S = DL.Stride;
            var rects = new int[(pieces.Count + shares.Count) * S];
            for (int i = 0; i < pieces.Count; i++)
            {
                var p = pieces[i];
                int o = i * S;
                rects[o] = p.x0;
                rects[o + 1] = p.y0;
                rects[o + 2] = p.w;
                rects[o + 3] = p.h;
                rects[o + 4] = bestX[i] + DL.PadHalf;
                rects[o + 5] = bestY[i] + DL.PadHalf;
                rects[o + 6] = DL.SizeBits(p.tw, p.th, p.w, p.h);
            }

            for (int d = 0; d < shares.Count; d++)
            {
                var sh = shares[d];
                var st = tiles[sh.srcTile0];
                int pi = pieceOfTile[sh.srcTile0];
                int o = (pieces.Count + d) * S;
                rects[o] = sh.x0;
                rects[o + 1] = sh.y0;
                rects[o + 2] = sh.w;
                rects[o + 3] = sh.h;
                // 元が拡大した区間なら、同じ倍率のテクセルを指す
                // 元が拡大した区間 (縦横それぞれ、ブロックの一辺 B → MagT テクセル)。90° 回転はないので、向きによらず横は横
                bool pmx = pieces[pi].tw != pieces[pi].w, pmy = pieces[pi].th != pieces[pi].h;
                int ScX(int v) => pmx ? v / B * MagT : v;
                int ScY(int v) => pmy ? v / B * MagT : v;
                rects[o + 4] = rects[pi * S + 4] + ScX(st.x - pieces[pi].x0);
                rects[o + 5] = rects[pi * S + 5] + ScY(st.y - pieces[pi].y0);
                rects[o + 6] = sh.t | DL.ReuseFlag | DL.SizeBits(ScX(sh.w), ScY(sh.h), sh.w, sh.h);
            }

            // ---- 共有を縦にまとめる: 向き・横の範囲が同じで、アトラスでの元が縦に続く (上下反転なら逆向きに続く) もの
            int sharesBefore = shares.Count;
            {
                var sh = Enumerable.Range(pieces.Count, shares.Count).Select(r => rects.Skip(r * S).Take(S).ToArray())
                    .OrderBy(a => a[0]).ThenBy(a => a[2]).ThenBy(a => a[6]).ThenBy(a => a[1]).ToList();
                var merged = new List<int[]>();
                foreach (var a in sh)
                {
                    var last = merged.Count > 0 ? merged[merged.Count - 1] : null;
                    // 向き・倍率 (横) が同じ
                    if (last != null && last[0] == a[0] && last[2] == a[2] && (last[6] & 0xFFFF) == (a[6] & 0xFFFF) && last[1] + last[3] == a[1] && last[4] == a[4])
                    {
                        int t = a[6] & 7;
                        bool vflip = t == 2 || t == 6;
                        int lth = DL.TexH(last[6], last[3]), ath = DL.TexH(a[6], a[3]);
                        // 同じ倍率 (テクセル / 画素) で、元が縦に続く
                        if ((long)lth * a[3] == (long)ath * last[3] && (!vflip ? a[5] == last[5] + lth : last[5] - ath == a[5]))
                        {
                            if (vflip) last[5] = a[5];
                            last[3] += a[3];
                            last[6] = (last[6] & ~DL.SizeMask) | DL.SizeBits(DL.TexW(last[6], last[2]), lth + ath, last[2], last[3]);
                            continue;
                        }
                    }

                    merged.Add((int[])a.Clone());
                }

                var nr = new int[(pieces.Count + merged.Count) * S];
                Array.Copy(rects, nr, pieces.Count * S);
                for (int d = 0; d < merged.Count; d++) Array.Copy(merged[d], 0, nr, (pieces.Count + d) * S, S);
                rects = nr;
                int nShares = merged.Count;
                shares = shares.Take(nShares).ToList(); // 数だけ合わせる (以降は数しか使わない)
            }

            req.log?.AppendLine($"  rd planner: block {B}, ΔE {T:0.#}, magnify {MagT}/{B}, tiles keep {nKeep} / shrink {nShrink} / share {nShare}, " +
                                $"pieces {pieces.Count}, shares {sharesBefore} → {shares.Count}, magnified tiles {nMag}, atlas {bestAw}x{bestAh}");
            int[] masks = null;
            if (pieceMask.Any(m => m != 0))
            {
                masks = new int[pieces.Count + shares.Count];
                for (int i = 0; i < pieces.Count; i++) masks[i] = pieceMask[i];
            }

            // 損得: 帯ごとの見積もり + 詰めたときの空き (圧縮前は数えるが、LZ4 ではほぼ消える)
            long usedArea = cells.Sum(c => (long)c.w * c.h);
            totalCost = planCost + ((long)bestAw * bestAh - usedArea) * bytesPx * (wRaw + wLz4 * Lz4Flat);
            return DL.FromRects(B, bestAw, bestAh, w, h, rects, masks, K, gx, symGridY ? Mod(centerY, B) : Mod(gy0, B));
        }

        // ---------------------------------------------------------------- 小さな関数

        static int Mod(int a, int m) => ((a % m) + m) % m;

        /// <summary>2 つの色の差 (乗算済み RGBA の 2 乗の和、0〜1 の値で)。</summary>
        static double Err2(Color32 a, Color32 b)
        {
            float aa = a.a / 255f, ba = b.a / 255f;
            float dr = a.r / 255f * aa - b.r / 255f * ba, dg = a.g / 255f * aa - b.g / 255f * ba, db = a.b / 255f * aa - b.b / 255f * ba, da = aa - ba;
            return dr * dr + dg * dg + db * db + da * da;
        }

        /// <summary>画素 n を解像度 d で記録するときのテクセルの数 (Sprite Variant Compressor と同じ: のりしろ込みで圧縮のブロックの倍数まで使う)。</summary>
        /// <summary>縮小の大きさの割合 (4 つ、小さい順、最後は 1)。のりしろ込みで圧縮のブロックの倍数になるテクセルの数 ÷ ブロックの一辺。</summary>
        internal static double[] ShrinkDensities(int B, int fb)
        {
            var sizes = Enumerable.Range(1, 64).Select(k => k * fb - DL.Pad).Where(t => t > 0 && t < B).ToList();
            if (sizes.Count > 3)
                sizes = new[] { 0.25, 0.5, 0.75 }.Select(f => sizes.OrderBy(t => Math.Abs(t - B * f)).First()).Distinct().ToList();
            var d = sizes.OrderBy(t => t).Select(t => (double)t / B).ToList();
            if (d.Count == 0) d.Add(1.0);
            while (d.Count < 3) d.Insert(0, d[0]);
            d.Add(1.0);
            return d.ToArray();
        }

        static int Texels(int n, double d, int fb)
        {
            if (Math.Abs(d - 1) < 1e-9) return n;
            int m = DL.CellSize((int)Math.Ceiling(n * d - 1e-6), fb) - DL.Pad;
            return m < n ? Math.Max(1, m) : n;
        }

        static bool IsFlat(Color32[][] work, int w, Tile tl)
        {
            foreach (var img in work)
            {
                var c0 = img[tl.y * w + tl.x];
                for (int y = tl.y; y < tl.y + tl.h; y++)
                    for (int x = tl.x; x < tl.x + tl.w; x++)
                    {
                        var c = img[y * w + x];
                        if (c.r != c0.r || c.g != c0.g || c.b != c0.b || c.a != c0.a) return false;
                    }
            }

            return true;
        }

        static int Bits(int m)
        {
            int c = 0;
            for (; m != 0; m &= m - 1) c++;
            return c;
        }

        /// <summary>色違いごとに絵が違う (ほかの色違いから予測できない画素が多い) 色違い (ビット)。その色違い専用のブロックにする。</summary>
        static int SpecialMask(bool[][] diff, bool[] opq, int w, Tile tl)
        {
            if (diff == null) return 0;
            int op = 0;
            for (int y = tl.y; y < tl.y + tl.h; y++)
                for (int x = tl.x; x < tl.x + tl.w; x++)
                    if (opq[y * w + x]) op++;
            int mask = 0;
            for (int k = 0; k < diff.Length && k < 31; k++)
            {
                var d = diff[k];
                if (d == null) continue;
                int c = 0;
                for (int y = tl.y; y < tl.y + tl.h; y++)
                    for (int x = tl.x; x < tl.x + tl.w; x++)
                        if (d[y * w + x]) c++;
                if (c >= 16 && c >= op * 0.15f) mask |= 1 << k;
            }

            return mask;
        }

        /// <summary>見た目の要約: 向き t で見たブロックを 2 x 2 に分けた平均 (L, a, b, 不透明度) を粗く丸めたもの。</summary>
        static ulong Signature(float[] L, float[] A, float[] Bc, float[] Al, int w, int x0, int y0, int B, int t)
        {
            ulong key = 1469598103934665603UL;
            int hb = B / 2;
            for (int qy = 0; qy < 2; qy++)
                for (int qx = 0; qx < 2; qx++)
                {
                    double l = 0, a = 0, b = 0, al = 0;
                    for (int j = qy * hb; j < (qy + 1) * hb; j++)
                        for (int i = qx * hb; i < (qx + 1) * hb; i++)
                        {
                            DL.Xf(t, B, B, i, j, out int si, out int sj);
                            int p = (y0 + sj) * w + x0 + si;
                            l += L[p] * Al[p];
                            a += A[p] * Al[p];
                            b += Bc[p] * Al[p];
                            al += Al[p];
                        }

                    double n = hb * hb;
                    foreach (int v in new[] { (int)Math.Floor(l / n / 12), (int)Math.Floor(a / n / 12), (int)Math.Floor(b / n / 12), (int)Math.Floor(al / n * 3) })
                    {
                        key ^= (ulong)(v + 1000);
                        key *= 1099511628211UL;
                    }
                }

            return key;
        }

        /// <summary>2 つの画素の色の差 (ΔE。不透明度の差は 1 あたり 100)。</summary>
        static float De(float[] L, float[] A, float[] B, float[] Al, int p, int q)
        {
            float ap = Al[p], aq = Al[q];
            if (ap <= 0 && aq <= 0) return 0;
            float dl = L[p] - L[q], da = A[p] - A[q], db = B[p] - B[q];
            return (float)Math.Sqrt(dl * dl + da * da + db * db) * Math.Max(ap, aq) + 100f * Math.Abs(ap - aq);
        }

        static float DeTo(float l0, float a0, float b0, float al0, float r, float g, float b, float a, float[] lin)
        {
            if (al0 <= 0 && a <= 1e-4f) return 0;
            float l1 = 0, a1 = 0, b1 = 0;
            if (a > 1e-4f)
            {
                int ri = Mathf.Clamp(Mathf.RoundToInt(r / a * 255f), 0, 255), gi = Mathf.Clamp(Mathf.RoundToInt(g / a * 255f), 0, 255),
                    bi = Mathf.Clamp(Mathf.RoundToInt(b / a * 255f), 0, 255);
                ToLab(lin[ri], lin[gi], lin[bi], out l1, out a1, out b1);
            }

            float dl = l0 - l1, da = a0 - a1, db = b0 - b1;
            return (float)Math.Sqrt(dl * dl + da * da + db * db) * Math.Max(al0, a) + 100f * Math.Abs(al0 - a);
        }

        static readonly Dictionary<(int, int), double[]> s_lsq = new Dictionary<(int, int), double[]>();

        /// <summary>
        /// 1 軸の最小二乗: 画素 n 個を、テクセル m 個をバイリニア (端は端のテクセル) で戻したときに画素の中心が一番近くなるテクセルを
        /// 求める行列 P (m x n)。テクセル = P · 画素。Sprite Variant Compressor の最小二乗のテクセルに近い (あちらは、のりしろのテクセルも使う)。
        /// </summary>
        static double[] LsqAxis(int n, int m)
        {
            lock (s_lsq)
                if (s_lsq.TryGetValue((n, m), out var hit)) return hit;
            var A = new double[n, m];
            for (int i = 0; i < n; i++)
            {
                double u = Math.Min(Math.Max((i + 0.5) * m / n - 0.5, 0), m - 1);
                int j0 = Math.Min((int)u, m - 1), j1 = Math.Min(j0 + 1, m - 1);
                double f = u - j0;
                A[i, j0] += 1 - f;
                A[i, j1] += f;
            }

            // (AᵀA + εI)⁻¹ Aᵀ をガウスの消去法で
            var M = new double[m, m + n];
            for (int a = 0; a < m; a++)
            {
                for (int b = 0; b < m; b++)
                {
                    double v = 0;
                    for (int i = 0; i < n; i++) v += A[i, a] * A[i, b];
                    M[a, b] = v + (a == b ? 1e-6 : 0);
                }

                for (int i = 0; i < n; i++) M[a, m + i] = A[i, a];
            }

            for (int c = 0; c < m; c++)
            {
                int piv = c;
                for (int r = c + 1; r < m; r++)
                    if (Math.Abs(M[r, c]) > Math.Abs(M[piv, c])) piv = r;
                if (piv != c)
                    for (int k = 0; k < m + n; k++) (M[c, k], M[piv, k]) = (M[piv, k], M[c, k]);
                double d = M[c, c];
                for (int k = 0; k < m + n; k++) M[c, k] /= d;
                for (int r = 0; r < m; r++)
                {
                    if (r == c || M[r, c] == 0) continue;
                    double f = M[r, c];
                    for (int k = 0; k < m + n; k++) M[r, k] -= f * M[c, k];
                }
            }

            var P = new double[m * n];
            for (int a = 0; a < m; a++)
                for (int i = 0; i < n; i++)
                    P[a * n + i] = M[a, m + i];
            lock (s_lsq) s_lsq[(n, m)] = P;
            return P;
        }

        /// <summary>ブロックを mx x my テクセルにする (縦横それぞれ最小二乗。乗算済み RGBA、0〜1 に収める)。</summary>
        static void LsqFit(float[] pm, int w, Tile tl, int mx, int my, double[] px, double[] py, float[] tex)
        {
            int W = tl.w, H = tl.h;
            var tmp = new double[H * mx * 4]; // 横だけ縮めたもの
            for (int y = 0; y < H; y++)
                for (int a = 0; a < mx; a++)
                    for (int c = 0; c < 4; c++)
                    {
                        double v = 0;
                        for (int x = 0; x < W; x++) v += px[a * W + x] * pm[((tl.y + y) * w + tl.x + x) * 4 + c];
                        tmp[(y * mx + a) * 4 + c] = v;
                    }

            for (int b = 0; b < my; b++)
                for (int a = 0; a < mx; a++)
                    for (int c = 0; c < 4; c++)
                    {
                        double v = 0;
                        for (int y = 0; y < H; y++) v += py[b * H + y] * tmp[(y * mx + a) * 4 + c];
                        tex[(b * mx + a) * 4 + c] = (float)Math.Min(1, Math.Max(0, v));
                    }

            // 乗算済みなので、色は不透明度を超えない
            for (int i = 0; i < mx * my; i++)
                for (int c = 0; c < 3; c++)
                    tex[i * 4 + c] = Math.Min(tex[i * 4 + c], tex[i * 4 + 3]);
        }

        /// <summary>ブロックを mx x my テクセルに縮める (受け持つ範囲の平均。乗算済み RGBA)。</summary>
        static void BoxDown(float[] pm, int w, Tile tl, int mx, int my, float[] tex)
        {
            for (int ty = 0; ty < my; ty++)
            {
                int y0 = tl.y + ty * tl.h / my, y1 = tl.y + Math.Max(ty * tl.h / my + 1, (ty + 1) * tl.h / my);
                for (int tx = 0; tx < mx; tx++)
                {
                    int x0 = tl.x + tx * tl.w / mx, x1 = tl.x + Math.Max(tx * tl.w / mx + 1, (tx + 1) * tl.w / mx);
                    float r = 0, g = 0, b = 0, a = 0;
                    int n = 0;
                    for (int y = y0; y < y1; y++)
                        for (int x = x0; x < x1; x++)
                        {
                            int q = (y * w + x) * 4;
                            r += pm[q];
                            g += pm[q + 1];
                            b += pm[q + 2];
                            a += pm[q + 3];
                            n++;
                        }

                    int o = (ty * mx + tx) * 4;
                    float inv = 1f / Math.Max(1, n);
                    tex[o] = r * inv;
                    tex[o + 1] = g * inv;
                    tex[o + 2] = b * inv;
                    tex[o + 3] = a * inv;
                }
            }
        }

        /// <summary>テクセル座標 (u, v。テクセルの中心が整数) で読む (バイリニア、または一番近いテクセル)。</summary>
        static void Sample(float[] tex, int mx, int my, float u, float v, bool point, out float r, out float g, out float b, out float a)
        {
            if (point)
            {
                int x = Mathf.Clamp(Mathf.RoundToInt(u), 0, mx - 1), y = Mathf.Clamp(Mathf.RoundToInt(v), 0, my - 1);
                int o = (y * mx + x) * 4;
                r = tex[o];
                g = tex[o + 1];
                b = tex[o + 2];
                a = tex[o + 3];
                return;
            }

            u = Mathf.Clamp(u, 0, mx - 1);
            v = Mathf.Clamp(v, 0, my - 1);
            int x0 = Math.Min((int)u, mx - 1), y0 = Math.Min((int)v, my - 1);
            int x1 = Math.Min(x0 + 1, mx - 1), y1 = Math.Min(y0 + 1, my - 1);
            float fx = u - x0, fy = v - y0;
            int o00 = (y0 * mx + x0) * 4, o10 = (y0 * mx + x1) * 4, o01 = (y1 * mx + x0) * 4, o11 = (y1 * mx + x1) * 4;
            float W00 = (1 - fx) * (1 - fy), W10 = fx * (1 - fy), W01 = (1 - fx) * fy, W11 = fx * fy;
            r = tex[o00] * W00 + tex[o10] * W10 + tex[o01] * W01 + tex[o11] * W11;
            g = tex[o00 + 1] * W00 + tex[o10 + 1] * W10 + tex[o01 + 1] * W01 + tex[o11 + 1] * W11;
            b = tex[o00 + 2] * W00 + tex[o10 + 2] * W10 + tex[o01 + 2] * W01 + tex[o11 + 2] * W11;
            a = tex[o00 + 3] * W00 + tex[o10 + 3] * W10 + tex[o01 + 3] * W01 + tex[o11 + 3] * W11;
        }

        /// <summary>リニアな RGB → CIE L*a*b* (D65)。</summary>
        static void ToLab(float r, float g, float b, out float L, out float A, out float B)
        {
            float x = (0.4124f * r + 0.3576f * g + 0.1805f * b) / 0.95047f;
            float y = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            float z = (0.0193f * r + 0.1192f * g + 0.9505f * b) / 1.08883f;
            float F(float t) => t > 0.008856f ? Mathf.Pow(t, 1f / 3f) : 7.787f * t + 16f / 116f;
            float fx = F(x), fy = F(y), fz = F(z);
            L = 116f * fy - 16f;
            A = 500f * (fx - fy);
            B = 200f * (fy - fz);
        }
    }
}
