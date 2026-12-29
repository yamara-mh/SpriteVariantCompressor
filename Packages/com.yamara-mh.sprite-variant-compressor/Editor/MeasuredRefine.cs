using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using DL = SpriteVariantCompressor.Editor.SpriteVariantBuilder.DiceLayout;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 拡大記録の「描き戻した誤差で選ぶ」: 2 回以上作る。
    /// <list type="number">
    /// <item>拡大なしで作り、シェーダーと同じ計算で描き戻して、ブロックごとの元画像との誤差を測る。</item>
    /// <item>同じブロックの境目で作り直す。誤差の減りの見積もり ÷ 増える容量が基準 (magnifyLambda) 以上のブロックを拡大し
    /// (縦横・横だけ・縦だけ)、描き戻すと縮小の許容誤差を超えた縮小の所は通常の記録にする。</item>
    /// <item>共有されていないブロックは、拡大のしかたを、実際に圧縮してみて選ぶ (ResolutionPick。色違いが 2 つ以上で、ASTC 8x8 以上のとき)。</item>
    /// <item>それも描き戻し、まだ崩れている所があれば直して作り直す (Repair。多くて RepairPasses 回)。崩れが一番少ないものを使う。</item>
    /// </list>
    /// </summary>
    internal static class MeasuredRefine
    {
        internal sealed class Feedback
        {
            /// <summary>1 回目 (拡大なしで作り、並べ方を覚える)。false = 2 回目 (覚えた境目で、誤差から選び直す)。</summary>
            public bool pass1 = true;
            public int block = -1, gridX, gridY;
            public bool mirror, mirrorStrict;
            public int[] rects1;
            /// <summary>1 回目を描き戻した絵 (色違いごと、作業用の画像の座標)。</summary>
            public Color32[][] rendered;
            /// <summary>2 回目の指定 (画素ごと): 拡大の向き (bit 1 = 横、bit 2 = 縦) と、縮小しない所。</summary>
            public byte[] mag;
            public bool[] noShrink;
            /// <summary>2 回目の指定: 圧縮してみて選んだ、区間ごとの記録のしかた (ResolutionPick)。</summary>
            public List<DL.Pick> picks;
            /// <summary>1 回目のパレット (null = パレットなし) と、その 1 辺のマスの数。</summary>
            public Color32[] palette;
            public int paletteGrid;
            /// <summary>手直しの magnify で拡大するように指定された範囲 (作業用の画像の画素。左下が原点)。</summary>
            public Rect[] asked;
            /// <summary>2 回目の指定: カラーシフトの専用のブロックを、拡大する所としない所で分けた範囲と、その倍率。</summary>
            public RectInt[] ownPieces;
            public float[] ownScale;
            /// <summary>カラーパレットで使い回す絵 (1 回目に探したもの。found = 探し終えたか)。</summary>
            public SpriteVariantBuilder.PaletteUnits units;
            public bool unitsFound;
            public string unitsLog;
            /// <summary>縮小したとき: 画素ごとの、縮小で失われた細かさ (拡大記録は元の解像度から作るので、これも取り戻せる)。</summary>
            public float[] detailLoss;
            /// <summary>FSR 1 で描くとき: 画素ごとの、縮小の前に線に沿ってならして変わった量 (階段・点線になった線がある所)。</summary>
            public float[] smoothed;
            /// <summary>画素ごとの、繊細な模様の明暗差 (FinePattern。色違いの平均)。</summary>
            public float[] pattern;
            /// <summary>1 回目で最適加工した作業用の画像と、そのログ (2 回目はこれを使う)。</summary>
            public Color32[][] optimized;
            /// <summary>1 回目で縮小した画像 (2 回目はこれを使う)。</summary>
            public Color32[][] small;
            public int smallW, smallH;
            public DetailSource detail;
            public float[] downscalePsnr;
            public string optimizedLog;
            /// <summary>1 回目で調べた位置ズレと、なだらかなグラデーションの割合 (2 回目も同じ画像なので使い回す)。</summary>
            public int[] alignX, alignY;
            public (bool gentle, float share)? gentle;
            public (MirrorDetector.Result v, MirrorDetector.Result h)? mirrorAxes;
            /// <summary>並べ方の下ごしらえと判定 (作業用の画像の内容ごと。2 回目の最初の画像は 1 回目と同じ)。</summary>
            public readonly Dictionary<ulong, SpriteVariantBuilder.DiceLayout.ShareCache> shareCaches = new Dictionary<ulong, SpriteVariantBuilder.DiceLayout.ShareCache>();
            /// <summary>1 回目の段階ごとの時間 (ログ用) と、1 回目のあとの描き戻し・指定作りの時間。</summary>
            public string pass1Times;
            /// <summary>2 回目の最後の並べ方と、そのときの作業用の画像 (Repair で、まだ崩れている所を探す)。</summary>
            public int[] rects2;
            public Color32[][] work2;
            public int w2, h2;
            /// <summary>Repair の結果 (ログ用。3 回目以降を作っていれば入る)。</summary>
            public string repairLog;
            public double betweenSeconds;
        }

        /// <summary>今のビルドの記録 (ビルドは 1 つずつ動く。並列のバッチでも混ざらないようにスレッドごと)。</summary>
        [ThreadStatic] static Feedback s_current;

        internal static Feedback Current => s_current;

        /// <summary>縮小の所を通常の記録に戻す: 描き戻した色の差が縮小の許容誤差を超える画素が、区間のこの割合以上。</summary>
        internal static double ShrinkFallbackRatio = 0.1;

        /// <summary>共有先の誤差を共有の元の得に足す (足すと、共有先が拡大に付いてこられない所まで拡大しやすい)。</summary>
        internal static bool ShareCredit = false;

        /// <summary>拡大で、そのブロックを指す共有が分かれる分 (共有先 1 つにつき四角形 1 つ) を損に数える。</summary>
        internal static bool CountSharedSplits = true;

        /// <summary>共有先 1 つが分かれて増える四角形の数 (続いた共有の真ん中で分かれると 2 つ増える)。</summary>
        internal static double SharedSplitQuads = 2;

        /// <summary>縮小で失われた分のうち、画像全体の平均のこの倍を超える分だけを、拡大記録で取り戻す得として数える。</summary>
        internal static double DetailFloor = 6;

        /// <summary>FSR 1 で描くとき、ならして変わった量 (色違い 1 つあたりの RGB の差の 2 乗の和) がこれを超える画素が、ブロックのこの割合以上なら拡大しない。</summary>
        internal static double SmoothedPixel = 0.002, SmoothedShare = 0.1;

        /// <summary>記録のしかたを、圧縮してみて選ぶ (ResolutionPick)。</summary>
        internal static bool PickResolution = true;

        /// <summary>この設定で 2 回以上作るか。</summary>
        internal static bool Enabled(SpriteVariantBuildSettings s) =>
            s.magnifyComplexAreas && s.AllowsScaledAreas && s.diceBlockSize >= 0 &&
            s.meshType != SVCMeshType.FullRect && !s.HasBase;

        /// <summary>拡大で減る誤差の割合の見積もり (倍率 m。2 倍で 7 割)。</summary>
        static double MagnifyReduce(double m) => 0.7 * (1 - 1 / (m * m)) / 0.75;

        /// <summary>拡大記録を使う設定なら 2 回以上作る。そうでなければ 1 回。</summary>
        internal static SvcSetData Build(SpriteVariantBuildSettings settings, Func<SvcSetData> build)
        {
            if (!Enabled(settings) || s_current != null) return build();
            var fb = new Feedback();
            s_current = fb;
            try
            {
                var d0 = build();
                if (d0 == null || !d0.IsDiced || fb.block <= 0 || fb.rects1 == null) return d0;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                fb.rendered = RenderWork(d0);
                fb.palette = SVCRender.DecodedOf(d0)?.palette;
                fb.paletteGrid = d0.gridSize;
                fb.betweenSeconds = sw.Elapsed.TotalSeconds;
                fb.pass1 = false;
                var d1 = build();
                if (d1 == null || !d1.IsDiced || d1.VariantCount != 1 || settings.noRepair || !FixDamage(settings)) return d1;
                // 直しては描き戻して確かめる。作り直すと圧縮のブロックの切れ目がずれ、無事だった所が崩れることもあるので、崩れの一番少ないものを使う
                var best = d1;
                double bestLeft = double.MaxValue;
                for (int i = 0; ; i++)
                {
                    bool more = Repair(RenderWork(d1), settings, fb, i < RepairPasses, out double left);
                    if (left < bestLeft) (best, bestLeft) = (d1, left);
                    if (!more) return best;
                    d1 = build();
                    if (d1 == null || !d1.IsDiced) return best;
                }
            }
            finally
            {
                s_current = null;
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
                var img = SVCRender.RenderVariant(data, k, 1, out int W, out int H, workScale: true);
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

        static double Err2(Color32 a, Color32 b)
        {
            float aa = a.a / 255f, ba = b.a / 255f;
            float dr = a.r / 255f * aa - b.r / 255f * ba, dg = a.g / 255f * aa - b.g / 255f * ba, db = a.b / 255f * aa - b.b / 255f * ba, da = aa - ba;
            return dr * dr + dg * dg + db * db + da * da;
        }

        /// <summary>
        /// 拡大の得を数えるとき、まわりと同じ向きの色のずれ (3 × 3 の平均) を、画素ごとの誤差に加えて重く数える倍率 (0 = しない)。
        /// 細い輪郭の色が薄くなるのは、向きがばらばらの圧縮の粒より目に付くが、画素ごとの誤差では区別できない。
        /// 拡大する量は少し増える (測った組で、インデックスが 4〜7 %)。
        /// </summary>
        internal static float FadeWeight = 2f;

        /// <summary>画素 (x, y) のまわり 3 × 3 の、色のずれ (乗算済み RGBA) の平均の 2 乗。</summary>
        static double Faded(Color32[] a, Color32[] b, int w, int h, int x, int y)
        {
            float dr = 0, dg = 0, db = 0, da = 0;
            int n = 0;
            for (int yy = Math.Max(0, y - 1); yy <= Math.Min(h - 1, y + 1); yy++)
                for (int xx = Math.Max(0, x - 1); xx <= Math.Min(w - 1, x + 1); xx++)
                {
                    var p = a[yy * w + xx];
                    var q = b[yy * w + xx];
                    float pa = p.a / 255f, qa = q.a / 255f;
                    dr += p.r / 255f * pa - q.r / 255f * qa;
                    dg += p.g / 255f * pa - q.g / 255f * qa;
                    db += p.b / 255f * pa - q.b / 255f * qa;
                    da += pa - qa;
                    n++;
                }

            return ((double)dr * dr + dg * dg + db * db + da * da) / (n * n);
        }

        /// <summary>この設定で、ASTC の圧縮で崩れた所を拡大するか (色違いなし・見直しが 1 回以上)。</summary>
        static bool FixDamage(SpriteVariantBuildSettings s) => s.noVariants && s.paletteRefinePasses >= 1;

        /// <summary>崩れとみなす色のずれ (ΔE)。「拡大記録の基準」が既定 (0.02) のときの値で、基準を半分にすると 0.7 倍になる。</summary>
        internal static float DamageDeltaE = 6f;

        /// <summary>
        /// 画素ごとの、圧縮で崩れた度合い (ΔE): 描き戻した絵との色の差を、向き (明るい・暗い、色み) を残したまま少しぼかした大きさ。
        /// 1 画素ごとのざらつきは打ち消し合って小さくなり、線の欠け・輪郭のまわりのにじみ・ブロックの形の色むらが残る。
        /// </summary>
        static float[] DamageMap(Color32[][] work, Color32[][] rend, int w, int h, float blur = 0.8f, bool quiet = true)
        {
            int n = w * h;
            var res = new float[n];
            for (int k = 0; k < work.Length; k++)
            {
                float[] a = DL.LabPremulImage(Downscaler.Premul(work[k])), b = DL.LabPremulImage(Downscaler.Premul(rend[k]));
                var sq = new float[n];
                for (int c = 0; c < 3; c++)
                {
                    var d = new float[n];
                    for (int q = 0; q < n; q++) d[q] = a[q * 4 + c] * a[q * 4 + 3] - b[q * 4 + c] * b[q * 4 + 3];
                    EdgeSmooth.Smooth(ref d, w, h, blur);
                    for (int q = 0; q < n; q++) sq[q] += d[q] * d[q];
                }

                // 静かな所の薄い線の途切れは、色の差は小さくても目に付く。模様や輪郭の多い所の同じ差は、まぎれて見えにくい
                var spread = new float[n];
                for (int c = 0; c < 3; c++)
                {
                    float[] m = new float[n], m2 = new float[n];
                    for (int q = 0; q < n; q++)
                    {
                        m[q] = a[q * 4 + c] * a[q * 4 + 3];
                        m2[q] = m[q] * m[q];
                    }

                    EdgeSmooth.Smooth(ref m, w, h, 3f);
                    EdgeSmooth.Smooth(ref m2, w, h, 3f);
                    for (int q = 0; q < n; q++) spread[q] += Math.Max(0, m2[q] - m[q] * m[q]);
                }

                for (int q = 0; q < n; q++) res[q] = Math.Max(res[q], Mathf.Sqrt(sq[q]) * (quiet ? Mathf.Clamp(QuietSpread / (Mathf.Sqrt(spread[q]) + QuietSpread / 4), 1, QuietMax) : 1));
            }

            return res;
        }

        /// <summary>3 回目以降で直す崩れ (ΔE。DamageMap の大きい方から RepairShare 分の 1 の画素の平均): 拡大記録を強める所と、縮小をやめる所 (縮小の方は、ディザの粒を数えないように広くぼかして測る)。</summary>
        internal static float RepairDeltaE = 6f, RepairShrinkDeltaE = 0.6f;
        internal static int RepairShare = 16;

        /// <summary>magnify で指定された範囲にかかるブロックか (かすめただけのブロックは数えない)。</summary>
        static bool Asked(Feedback f, int x0, int y0, int x1, int y1)
        {
            if (f.asked == null) return false;
            foreach (var r in f.asked)
            {
                float ow = Math.Min(x1, r.xMax) - Math.Max(x0, r.xMin), oh = Math.Min(y1, r.yMax) - Math.Max(y0, r.yMin);
                if (ow > 0 && oh > 0 && ow * oh >= 0.1f * Math.Min(r.width * r.height, (x1 - x0) * (y1 - y0))) return true;
            }

            return false;
        }

        /// <summary>magnify で指定されたブロックは、作り直すかどうかの線引きをこの倍にする (少しの崩れでも直す)。</summary>
        const float AskedCut = 0.6f;

        /// <summary>直して作り直す回数の上限。</summary>
        internal static int RepairPasses = 2;

        /// <summary>拡大したブロックの倍率を上げる段の数。1 段で、のりしろ込みの大きさが圧縮のブロック 1 つ分増える。</summary>
        internal static int RepairSteps = 2;

        /// <summary>まわりが静かな所の崩れを重く数える: まわりの色のばらつき (ΔE) が QuietSpread 以下なら 1 倍より大きくし、最大 QuietMax 倍。</summary>
        internal static float QuietMax = 2f, QuietSpread = 10f;

        /// <summary>3 回目以降で増やしてよいインデックスの容量 (2 回目に対する割合)。崩れの大きい所から、この分まで直す。</summary>
        internal static double RepairBudget = 0.12;

        /// <summary>
        /// 2 回目を描き戻して、まだ圧縮で崩れている所を直す指定を足す: 拡大していないブロックは拡大し、拡大したブロックはもう一段上の倍率にし、
        /// 縮小した区間は縮小をやめる。直す所が無ければ false。
        /// </summary>
        static bool Repair(Color32[][] rend, SpriteVariantBuildSettings s, Feedback f, bool plan, out double excess)
        {
            excess = 0;
            int w = f.w2, h = f.h2, n = w * h, B = f.block, K = f.work2?.Length ?? 0;
            if (f.rects2 == null || K == 0 || f.mag == null || f.mag.Length != n || rend.Length != K) return false;
            for (int k = 0; k < K; k++)
                if (rend[k] == null || rend[k].Length != n || f.work2[k].Length != n)
                    return false;
            var damage = DamageMap(f.work2, rend, w, h);
            var wide = DamageMap(f.work2, rend, w, h, 2f, false);
            float cut = RepairDeltaE * Mathf.Sqrt(s.magnifyLambda / 0.02f), cutSmall = RepairShrinkDeltaE * Mathf.Max(0.25f, s.shrinkDeltaE / 2f);
            int more = 0, stronger = 0, unshrunk = 0, left = 0, finest = 0;
            // 記録に使うテクセル数の増え方 (のりしろは数えない) で、直す所を選ぶ
            int cell = Math.Max(1, SVCFormats.Block(s.indexBlock));
            double mf = s.MagnifyFactorFor(B), used = 0, budget = 0;
            ClumpLevel damageLevel = new ClumpLevel(damage, w, h, B, RepairShare), wideLevel = new ClumpLevel(wide, w, h, B, RepairShare);
            double Step(int i) => i == 0 ? mf : ((Math.Ceiling((B * mf + s.Padding) / cell) + i) * cell - s.Padding) / B;
            var found = new List<(float level, int x0, int y0, int x1, int y1, bool small, byte mag, double cost)>();
            for (int i = 0; i < f.rects2.Length / DL.Stride; i++)
            {
                int o = i * DL.Stride;
                int x0 = f.rects2[o], y0 = f.rects2[o + 1], rw = f.rects2[o + 2], rh = f.rects2[o + 3], t = f.rects2[o + 6];
                if ((t & DL.ReuseFlag) != 0) continue;
                int tw = DL.TexW(t, rw), th = DL.TexH(t, rh);
                bool small = tw <= rw && th <= rh && (tw < rw || th < rh);
                budget += (double)tw * th * RepairBudget;
                // 縮小した区間もブロックごとに見る (長い区間の一部だけ崩れているなら、そこだけ通常の記録に戻す)
                for (int by = y0; by < y0 + rh; by += B)
                    for (int bx = x0; bx < x0 + rw; bx += B)
                    {
                        int a0 = Math.Max(0, bx), b0 = Math.Max(0, by), a1 = Math.Min(w, Math.Min(bx + B, x0 + rw)), b1 = Math.Min(h, Math.Min(by + B, y0 + rh));
                        if (a1 <= a0 || b1 <= b0) continue;
                        float level = (small ? wideLevel : damageLevel).Block(a0, b0, a1, b1) / (small ? cutSmall : cut);
                        if (Asked(f, a0, b0, a1, b1)) level /= AskedCut;
                        if (level < 1) continue;
                        excess += (level - 1) * (a1 - a0) * (b1 - b0);
                        byte m = f.mag[b0 * w + a0];
                        if (!small && m >> 2 >= RepairSteps) // もう一番細かい
                        {
                            finest++;
                            continue;
                        }

                        double scale = small ? 1 - (double)tw * th / (rw * rh) : m == 0 ? mf * mf - 1 : Step(m + 4 >> 2) * Step(m + 4 >> 2) - Step(m >> 2) * Step(m >> 2);
                        found.Add((level, a0, b0, a1, b1, small, m, (a1 - a0) * (b1 - b0) * scale));
                    }
            }

            if (!plan)
            {
                f.repairLog += $"\n  repair: last: excess {excess:0} ({finest} blocks at the finest step)";
                return false;
            }

            foreach (var c in found.OrderByDescending(c => c.level))
            {
                if (used + c.cost > budget)
                {
                    left++;
                    continue;
                }

                used += c.cost;
                if (c.small) unshrunk++;
                else if (c.mag == 0) more++;
                else stronger++;
                for (int y = c.y0; y < c.y1; y++)
                    for (int x = c.x0; x < c.x1; x++)
                        if (c.small) f.noShrink[y * w + x] = true;
                        else f.mag[y * w + x] = (byte)(c.mag == 0 ? 3 : (c.mag | 3) + 4);
            }

            f.repairLog = (f.repairLog != null ? f.repairLog + "\n" : "") + $"  repair: still damaged (excess {excess:0}, {finest} blocks at the finest step): magnify {more} more blocks, {stronger} blocks one step finer, {unshrunk} blocks not shrunk{(left > 0 ? $", {left} blocks left (size budget)" : "")}";
            f.work2 = null;
            f.rects2 = null;
            return more + stronger + unshrunk > 0;
        }

        /// <summary>専用のブロックを拡大する崩れの下限 (ふつうのブロックの下限に対する倍率。崩れは、まわりが静かな所を重く数えて測る)。</summary>
        internal static float OwnDamage = 0.5f;

        /// <summary>
        /// カラーシフトの専用のブロックのうち、拡大記録する所: 圧縮で崩れた所 (小さな文字・細い線など) と、手直しの magnify で指定された所。
        /// 誤差の減りと容量の比べでは選ばない (専用のブロックは誤差の大きい所の集まりなので、ほとんどが選ばれて配布が 3 割増える)。
        /// 横につながった専用のブロックは、拡大する所としない所で分ける。戻り値は拡大するブロックの数。
        /// </summary>
        static int PlanOwn(int w, int h, SpriteVariantBuildSettings s, Feedback f, float[] damage, float damageMin, int fb)
        {
            var rects = new List<RectInt>();
            var scale = new List<float>();
            int count = 0;
            var level = damage != null ? new ClumpLevel(damage, w, h, 16, 8) : null;
            foreach (var p in s.ownPieces)
            {
                int side = s.ownBlock;
                float auto = s.MagnifyFactorFor(side), finer = auto + (float)fb / side;
                for (int x0 = p.xMin; x0 < p.xMax; x0 += side)
                {
                    int x1 = Math.Min(p.xMax, x0 + side);
                    float m = 1;
                    if (Asked(f, x0, p.yMin, x1, p.yMax)) m = finer;
                    else if (level != null && level.Alone(x0, p.yMin, x1, p.yMax) >= damageMin) m = auto;

                    if (m > 1) count++;
                    if (x0 > p.xMin && scale[scale.Count - 1] == m) rects[rects.Count - 1] = new RectInt(rects[rects.Count - 1].x, p.y, x1 - rects[rects.Count - 1].x, p.height);
                    else
                    {
                        rects.Add(new RectInt(x0, p.y, x1 - x0, p.height));
                        scale.Add(m);
                    }
                }
            }

            (f.ownPieces, f.ownScale) = (rects.ToArray(), scale.ToArray());
            return count;
        }

        /// <summary>カラーパレットで使い回す絵のうち、拡大記録するものを決める (ふつうのブロックと同じ、誤差の減りと容量の比べ)。</summary>
        internal static void PlanOwnUnits(SpriteVariantBuilder.PaletteUnits units, SpriteVariantBuildSettings s, Color32[][] rendered, StringBuilder log)
        {
            if (!s.magnifyComplexAreas) return;
            int n = SpriteVariantBuilder.PlanUnits(units, rendered, s, MagnifyReduce(s.MagnifyFactorFor(24)), Err2);
            log.AppendLine($"  layout: repeated pictures magnified {n} of {units.slots.Count}");
        }

        /// <summary>
        /// 2 回目の指定を決める: 1 回目の区間と描き戻した絵から、拡大するブロックの向きと、縮小しない所。
        /// </summary>
        internal static void Plan(Color32[][] work, int w, int h, SpriteVariantBuildSettings s, Feedback f, int fb, float bpp, StringBuilder log)
        {
            int n = w * h, K = work.Length;
            f.mag = new byte[n];
            f.noShrink = new bool[n];
            var rend = f.rendered;
            if (rend == null || rend.Length != K || f.rects1 == null) return;
            for (int k = 0; k < K; k++)
                if (rend[k] == null || rend[k].Length != n || work[k] == null || work[k].Length != n)
                    return;

            // 画素ごとの、1 回目の記録のされ方: 1 = そのまま、2 = 縮小、3 = 共有・拡大など (重なれば大きい方)
            var kind = new byte[n];
            int R = f.rects1.Length / DL.Stride;
            for (int i = 0; i < R; i++)
            {
                int o = i * DL.Stride;
                int x0 = f.rects1[o], y0 = f.rects1[o + 1], rw = f.rects1[o + 2], rh = f.rects1[o + 3], t = f.rects1[o + 6];
                int tw = DL.TexW(t, rw), th = DL.TexH(t, rh);
                byte kd = (t & DL.ReuseFlag) != 0 ? (byte)3 : tw == rw && th == rh ? (byte)1 : tw <= rw && th <= rh ? (byte)2 : (byte)3;
                for (int y = Math.Max(0, y0); y < Math.Min(h, y0 + rh); y++)
                    for (int x = Math.Max(0, x0); x < Math.Min(w, x0 + rw); x++)
                        if (kind[y * w + x] < kd) kind[y * w + x] = kd;
            }

            // カラーシフトの専用のブロックは格子に乗っていないので、別に決める (PlanOwn)
            int hGrid = s.ownPieces != null ? Math.Min(h, s.ownPiecesFrom) : h, ownMagnified = 0;
            for (int q = hGrid * w; q < n; q++) kind[q] = 0;

            // 専用のブロックの間 (のりしろ) は描かないので、崩れに数えない。そのままだと、ブロックの縁がすべて崩れて見える
            if (s.ownPieces != null)
            {
                var own = new bool[n];
                foreach (var p in s.ownPieces)
                    for (int y = p.yMin; y < Math.Min(h, p.yMax); y++)
                        for (int x = p.xMin; x < Math.Min(w, p.xMax); x++) own[y * w + x] = true;
                for (int k = 0; k < rend.Length; k++)
                    for (int q = hGrid * w; q < n; q++)
                        if (!own[q]) rend[k][q] = work[k][q];
            }

            // ---- 縮小の確かめ: 縮小した区間ごとに、描き戻した色の差が許容誤差を超える画素の割合
            int fallback = 0, shrunk = 0;
            if (s.shrinkSimpleAreas)
            {
                float tol = Mathf.Max(0.5f, s.shrinkDeltaE);
                // 縮小を決めたときと同じ、見分けにくいノイズを除いた絵と比べる
                var pmw = work.Select(Downscaler.Premul).ToArray();
                var view = s.filterMode == SVCFilter.Point ? pmw : DL.ShrinkView(pmw, w, h, tol);
                for (int i = 0; i < R; i++)
                {
                    int o = i * DL.Stride;
                    int x0 = f.rects1[o], y0 = f.rects1[o + 1], rw = f.rects1[o + 2], rh = f.rects1[o + 3], t = f.rects1[o + 6];
                    if ((t & DL.ReuseFlag) != 0) continue;
                    int tw = DL.TexW(t, rw), th = DL.TexH(t, rh);
                    if (!(tw <= rw && th <= rh && (tw < rw || th < rh))) continue;
                    shrunk++;
                    int over = 0, area = 0;
                    for (int y = Math.Max(0, y0); y < Math.Min(h, y0 + rh); y++)
                        for (int x = Math.Max(0, x0); x < Math.Min(w, x0 + rw); x++)
                        {
                            int q = y * w + x;
                            bool vis = false, bad = false;
                            for (int k = 0; k < K && !bad; k++)
                            {
                                var a = work[k][q];
                                var b = rend[k][q];
                                if (a.a == 0 && b.a == 0) continue;
                                vis = true;
                                float ba = b.a / 255f;
                                var v = view[k];
                                bad = DL.PremulDE(v[q * 4], v[q * 4 + 1], v[q * 4 + 2], v[q * 4 + 3], b.r / 255f * ba, b.g / 255f * ba, b.b / 255f * ba, ba) > tol;
                            }

                            if (!vis) continue;
                            area++;
                            if (bad) over++;
                        }

                    if (area == 0 || over < Math.Max(1, ShrinkFallbackRatio * area)) continue;
                    fallback++;
                    for (int y = Math.Max(0, y0); y < Math.Min(h, y0 + rh); y++)
                        for (int x = Math.Max(0, x0); x < Math.Min(w, x0 + rw); x++)
                            f.noShrink[y * w + x] = true;
                }
            }

            // ---- 拡大: 1 回目の境目のブロックごとに、そのまま記録した画素の誤差 × 減る割合 (得) と、増えるインデックスの容量 (損)
            int askedCount = 0, jagged = 0, patterned = 0, repaired = 0, magX = 0, magY = 0, magXY = 0, splitDests = 0, totalShares = 0, maxIn = 0;
            if (s.magnifyComplexAreas)
            {
                int B = f.block;
                double mf = s.MagnifyFactorFor(B);
                // 縮小したときに、拡大で取り戻せる細かさの割合 (元の解像度 1 / 縮小率 まで拡大すれば全部)
                double ds = Mathf.Clamp(s.downscale, 0.1f, 1f);
                double recover = f.detailLoss != null && ds < 0.999 ? Math.Min(1, (mf - 1) / (1 / ds - 1)) : 0;
                // 縮小で失われた分は、画像全体の平均の DetailFloor (6) 倍を超える所だけ数える (縮小を選んだ以上、全体のぼけは受け入れる。
                // 線・文字など、縮小で特に崩れる所だけを元の解像度に戻す。全部数えるとほぼ全部を拡大して、縮小しないより大きくなる)
                double lossFloor = 0;
                if (recover > 0)
                {
                    double sum = 0;
                    long cnt = 0;
                    for (int q = 0; q < w * h; q++)
                        if (kind[q] != 0 && f.detailLoss[q] > 0)
                        {
                            sum += f.detailLoss[q];
                            cnt++;
                        }

                    lossFloor = cnt > 0 ? DetailFloor * sum / cnt : 0;
                }
                double rho = MagnifyReduce(mf);
                double gainBytes = 1 / Math.Max(1e-6, s.magnifyLambda);
                // 四角形が分かれる (となりと拡大のしかたが違う) ときの、境目 1 つあたりの容量 (四角形の半分)
                double quadHalf = SpriteVariantBuilder.SpriteQuadBytes * 0.5;
                double Bytes(int tw, int th) => (double)DL.CellSize(tw, fb) * DL.CellSize(th, fb) * bpp / 8;
                float patternMin = s.magnifyPattern > 0 ? FinePattern.Threshold(s.magnifyPattern) : float.MaxValue;
                if (s.magnifyPattern > 0 && f.pattern == null)
                {
                    f.pattern = new float[n];
                    foreach (var img in work)
                    {
                        var m = FinePattern.Map(Downscaler.Premul(img), w, h);
                        for (int q = 0; q < n; q++) f.pattern[q] += m[q] / K;
                    }
                }

                int Mod(int a, int m) => ((a % m) + m) % m;
                int sx = Mod(f.gridX, B) - B, sy = Mod(f.gridY, B) - B;
                int nx = (w - sx + B - 1) / B, ny = (hGrid - sy + B - 1) / B;
                var err = new double[nx * ny];
                var gx = new double[nx * ny];
                var gy = new double[nx * ny];
                var ok = new bool[nx * ny];
                var fine = new bool[nx * ny]; // 繊細な模様のブロック (基準に関係なく拡大する)
                var damaged = new bool[nx * ny]; // 圧縮で崩れたブロック (同じく)
                var damage = FixDamage(s) ? DamageMap(work, rend, w, h, quiet: false) : null;
                float damageMin = DamageDeltaE * Mathf.Sqrt(s.magnifyLambda / 0.02f);
                if (s.ownPieces != null) ownMagnified = PlanOwn(w, h, s, f, damage != null ? DamageMap(work, rend, w, h) : null, damageMin * OwnDamage, fb);
                var patternLevel = s.magnifyPattern > 0 ? new ClumpLevel(f.pattern, w, h, B, 3) : null;
                var damageLevel = damage != null ? new ClumpLevel(damage, w, h, B, 8) : null;
                // 色違いなしは、崩れた所 (damaged) を別に選んでいるので、色が薄くなった所を重くしない
                float fade = s.noVariants ? 0 : FadeWeight;
                var gain = new float[n]; // 画素ごとの、拡大で取り戻せる誤差 (そのまま記録した画素だけ)
                int Cell(int x, int y) => (y - sy) / B * nx + (x - sx) / B;
                for (int cy = 0; cy < ny; cy++)
                    for (int cx = 0; cx < nx; cx++)
                    {
                        int bx = sx + cx * B, by = sy + cy * B;
                        int x0 = Math.Max(0, bx), y0 = Math.Max(0, by), x1 = Math.Min(w, bx + B), y1 = Math.Min(h, by + B);
                        if (x1 <= x0 || y1 <= y0) continue;
                        double ex = 0, ey = 0;
                        int normal = 0, other = 0, jag = 0;
                        for (int y = y0; y < y1; y++)
                            for (int x = x0; x < x1; x++)
                            {
                                int q = y * w + x;
                                if (kind[q] == 0) continue;
                                if (kind[q] != 1)
                                {
                                    other++;
                                    continue;
                                }

                                normal++;
                                if (f.smoothed != null && f.smoothed[q] > SmoothedPixel * K) jag++;
                                double e = recover > 0 ? Math.Max(0, f.detailLoss[q] - lossFloor) * recover / Math.Max(1e-6, rho) : 0;
                                for (int k = 0; k < K; k++)
                                {
                                    var a = work[k][q];
                                    e += Err2(a, rend[k][q]);
                                    if (fade > 0) e += fade * Faded(work[k], rend[k], w, h, x, y);
                                    if (x + 1 < x1) ex += Err2(a, work[k][q + 1]);
                                    if (y + 1 < y1) ey += Err2(a, work[k][q + w]);
                                }

                                gain[q] = (float)e;
                            }

                        int c = cy * nx + cx;
                        // そのまま記録したブロックだけ (縮小・共有の所は拡大しない)
                        ok[c] = normal > 0 && other * 4 <= normal;
                        fine[c] = ok[c] && s.magnifyPattern > 0 && patternLevel.Block(x0, y0, x1, y1) >= patternMin;
                        if (ok[c] && damage != null)
                            damaged[c] = damageLevel.Block(x0, y0, x1, y1) >= damageMin; // 崩れの大きい方から 8 分の 1 の画素の平均

                        // 階段・点線になった線がある所は、FSR 1 なら細かく持つほど段が強まって線が濃くなる。縮小したまま EASU に任せる
                        if (ok[c] && !fine[c] && !damaged[c] && jag > 0 && jag >= SmoothedShare * normal)
                        {
                            ok[c] = false;
                            jagged++;
                        }

                        gx[c] = ex;
                        gy[c] = ey;
                    }

                var gainLevel = new ClumpLevel(gain, w, h, B, 0);
                for (int cy = 0; cy < ny; cy++)
                    for (int cx = 0; cx < nx; cx++)
                    {
                        int x0 = Math.Max(0, sx + cx * B), y0 = Math.Max(0, sy + cy * B), x1 = Math.Min(w, sx + cx * B + B), y1 = Math.Min(h, sy + cy * B + B);
                        if (x1 > x0 && y1 > y0 && ok[cy * nx + cx]) err[cy * nx + cx] = gainLevel.Block(x0, y0, x1, y1);
                    }

                // 共有されているブロック: 拡大すると、そこを指す共有先は拡大した区間を別の四角形で指すことになり、
                // 続いていた共有 (区間の共有・列) がそこで分かれる。共有先 1 つにつき四角形 SharedSplitQuads 個分の損として数える
                var sharedIn = new int[nx * ny];
                if (CountSharedSplits)
                {
                    var lastDest = new int[nx * ny];
                    for (int c = 0; c < lastDest.Length; c++) lastDest[c] = -1;
                    for (int i = 0; i < R; i++)
                    {
                        int o = i * DL.Stride;
                        int t = f.rects1[o + 6];
                        if ((t & DL.ReuseFlag) == 0) continue;
                        totalShares++;
                        int tw = DL.TexW(t, f.rects1[o + 2]), th = DL.TexH(t, f.rects1[o + 3]);
                        if ((t & 1) != 0) (tw, th) = (th, tw); // 縦横を入れ替える向き
                        int ax0 = f.rects1[o + 4], ay0 = f.rects1[o + 5], ax1 = ax0 + tw, ay1 = ay0 + th;
                        for (int j = 0; j < R; j++)
                        {
                            int oj = j * DL.Stride;
                            int tj = f.rects1[oj + 6];
                            if ((tj & DL.ReuseFlag) != 0) continue;
                            int sw = f.rects1[oj + 2], sh = f.rects1[oj + 3];
                            int stw = DL.TexW(tj, sw), sth = DL.TexH(tj, sh);
                            int bx0 = Math.Max(ax0, f.rects1[oj + 4]), bx1 = Math.Min(ax1, f.rects1[oj + 4] + stw);
                            int by0 = Math.Max(ay0, f.rects1[oj + 5]), by1 = Math.Min(ay1, f.rects1[oj + 5] + sth);
                            if (bx0 >= bx1 || by0 >= by1) continue;
                            // 重なったアトラスの範囲を、元の区間の作業用の画像の座標に
                            int wx0 = f.rects1[oj] + (int)((long)(bx0 - f.rects1[oj + 4]) * sw / stw), wx1 = f.rects1[oj] + (int)((long)(bx1 - f.rects1[oj + 4]) * sw / stw);
                            int wy0 = f.rects1[oj + 1] + (int)((long)(by0 - f.rects1[oj + 5]) * sh / sth), wy1 = f.rects1[oj + 1] + (int)((long)(by1 - f.rects1[oj + 5]) * sh / sth);
                            for (int y = Math.Max(0, wy0); y < Math.Min(h, wy1); y += Math.Max(1, Math.Min(B, wy1 - y)))
                                for (int x = Math.Max(0, wx0); x < Math.Min(w, wx1); x += Math.Max(1, Math.Min(B, wx1 - x)))
                                {
                                    int c = Cell(x, y);
                                    if (c < 0 || c >= sharedIn.Length || lastDest[c] == i) continue;
                                    lastDest[c] = i;
                                    sharedIn[c]++;
                                }
                        }
                    }
                }

                foreach (int v in sharedIn) maxIn = Math.Max(maxIn, v);

                // 共有先の誤差は、共有の元のブロックの得に足す (元を拡大すると、共有先も同じテクセルを指して良くなる)
                for (int i = 0; i < R && ShareCredit; i++)
                {
                    int o = i * DL.Stride;
                    int t = f.rects1[o + 6];
                    if ((t & DL.ReuseFlag) == 0) continue;
                    int x0 = f.rects1[o], y0 = f.rects1[o + 1], rw = f.rects1[o + 2], rh = f.rects1[o + 3], ax = f.rects1[o + 4], ay = f.rects1[o + 5];
                    int src = -1;
                    for (int j = 0; j < R && src < 0; j++)
                    {
                        int oj = j * DL.Stride;
                        int tj = f.rects1[oj + 6];
                        if ((tj & DL.ReuseFlag) != 0) continue;
                        int tw = DL.TexW(tj, f.rects1[oj + 2]), th = DL.TexH(tj, f.rects1[oj + 3]);
                        if (ax >= f.rects1[oj + 4] && ax < f.rects1[oj + 4] + tw && ay >= f.rects1[oj + 5] && ay < f.rects1[oj + 5] + th)
                            src = j;
                    }

                    if (src < 0) continue;
                    int os = src * DL.Stride;
                    int sw = f.rects1[os + 2], sh = f.rects1[os + 3];
                    int stw = DL.TexW(f.rects1[os + 6], sw), sth = DL.TexH(f.rects1[os + 6], sh);
                    int px = f.rects1[os] + (int)((long)(ax - f.rects1[os + 4]) * sw / stw) + Math.Min(rw, B) / 2;
                    int py = f.rects1[os + 1] + (int)((long)(ay - f.rects1[os + 5]) * sh / sth) + Math.Min(rh, B) / 2;
                    if (px < 0 || py < 0 || px >= w || py >= h) continue;
                    double e = 0;
                    for (int y = Math.Max(0, y0); y < Math.Min(h, y0 + rh); y++)
                        for (int x = Math.Max(0, x0); x < Math.Min(w, x0 + rw); x++)
                        {
                            int q = y * w + x;
                            if (kind[q] != 3) continue;
                            for (int k = 0; k < K; k++) e += Err2(work[k][q], rend[k][q]);
                        }

                    err[Cell(px, py)] += e;
                }

                // そのまま記録した、共有されていないブロックは、記録のしかたを圧縮してみて選ぶ。1 枚だけのセットと、細かい圧縮 (6x6 以下) では
                // 得にならない (測った組で容量が増えた)。試すときはバイリニアと 1 画素ののりしろで描き戻すので、
                // 補間しないとき (Point) とのりしろのないときも使わない
                var tried = new bool[nx * ny];
                if (PickResolution && K > 1 && fb >= 8 && s.filterMode != SVCFilter.Point && !s.noPadding && s.ownPieces == null && f.units == null && recover <= 0)
                {
                    var chunks = new List<ResolutionPick.Chunk>();
                    int run = 0;
                    for (int i = 0; i < R; i++)
                    {
                        int o = i * DL.Stride;
                        int px0 = f.rects1[o], py0 = f.rects1[o + 1], px1 = px0 + f.rects1[o + 2], py1 = py0 + f.rects1[o + 3];
                        if (f.rects1[o + 6] != 0 || px0 < 0 || py0 < 0 || px1 > w || py1 > h) continue;
                        for (int cy = (py0 - sy) / B; cy < ny && sy + cy * B < py1; cy++)
                        {
                            run++;
                            for (int cx = (px0 - sx) / B; cx < nx && sx + cx * B < px1; cx++)
                            {
                                int c = cy * nx + cx, x0 = Math.Max(px0, sx + cx * B), y0 = Math.Max(py0, sy + cy * B), x1 = Math.Min(px1, sx + cx * B + B), y1 = Math.Min(py1, sy + cy * B + B);
                                if (!ok[c] || fine[c] || damaged[c] || sharedIn[c] > 0 || Asked(f, x0, y0, x1, y1))
                                {
                                    run++;
                                    continue;
                                }

                                double e = 0;
                                for (int y = y0; y < y1; y++)
                                    for (int x = x0; x < x1; x++) e += gain[y * w + x];
                                tried[c] = true;
                                chunks.Add(new ResolutionPick.Chunk { x0 = x0, y0 = y0, w = x1 - x0, h = y1 - y0, run = run, measured = e, gain = err[c] * rho });
                            }
                        }
                    }

                    f.picks = ResolutionPick.Choose(chunks, work, w, h, s, f, fb, bpp, fade, log);
                    if (f.picks == null) Array.Clear(tried, 0, tried.Length);
                }

                // 帯ごとに左から: 得 − 増える容量 − 四角形が分かれる分 が一番大きい拡大のしかた (しない も含む)
                for (int cy = 0; cy < ny; cy++)
                {
                    byte left = 0;
                    for (int cx = 0; cx < nx; cx++)
                    {
                        int c = cy * nx + cx;
                        int bx = sx + cx * B, by = sy + cy * B;
                        int x0 = Math.Max(0, bx), y0 = Math.Max(0, by), x1 = Math.Min(w, bx + B), y1 = Math.Min(h, by + B);
                        byte pick = 0;
                        bool asked = x1 > x0 && y1 > y0 && Asked(f, x0, y0, x1, y1);
                        if (asked)
                        {
                            // 見て選ばれた所: 縮小はやめ、自動で選ぶ倍率より 1 段細かくする
                            pick = 7;
                            askedCount++;
                            for (int y = y0; y < y1; y++)
                                for (int x = x0; x < x1; x++) f.noShrink[y * w + x] = true;
                        }
                        else if (fine[c] || damaged[c])
                        {
                            pick = 3;
                            if (fine[c]) patterned++;
                            else repaired++;
                        }
                        else if (ok[c] && !tried[c] && err[c] > 0 && x1 > x0 && y1 > y0)
                        {
                            int cw = x1 - x0, ch = y1 - y0;
                            int mw = Math.Max(cw + 1, (int)Math.Round(cw * mf)), mh = Math.Max(ch + 1, (int)Math.Round(ch * mf));
                            double baseB = Bytes(cw, ch);
                            double g = err[c] * rho * gainBytes;
                            double fx = gx[c] + gy[c] > 0 ? gx[c] / (gx[c] + gy[c]) : 0.5;
                            // 境目の分: 左と違えば 1 つ、拡大するなら右も (まだ決まっていないので、しないとみなして) 1 つ
                            double Seams(byte m) => ((m != left) ? quadHalf : 0) + (m != 0 ? quadHalf + sharedIn[c] * SharedSplitQuads * 2 * quadHalf : 0);
                            double best = -Seams(0);
                            double vXY = g - (Bytes(mw, mh) - baseB) - Seams(3);
                            double vX = g * fx - (Bytes(mw, ch) - baseB) - Seams(1);
                            double vY = g * (1 - fx) - (Bytes(cw, mh) - baseB) - Seams(2);
                            if (vXY > best) (best, pick) = (vXY, (byte)3);
                            if (vX > best) (best, pick) = (vX, (byte)1);
                            if (vY > best) (best, pick) = (vY, (byte)2);
                        }

                        left = pick;
                        if (pick == 0) continue;
                        splitDests += sharedIn[c];
                        if (pick >= 3) magXY++;
                        else if (pick == 1) magX++;
                        else magY++;
                        for (int y = y0; y < y1; y++)
                            for (int x = x0; x < x1; x++)
                                f.mag[y * w + x] = pick;
                    }
                }
            }

            if (ownMagnified > 0) log?.AppendLine($"  layout: own blocks magnified {ownMagnified}");
            log?.AppendLine($"  layout: measured refine (block {f.block}, grid {f.gridX},{f.gridY}): magnify {magXY} both + {magX} x + {magY} y blocks (×{s.MagnifyFactorFor(f.block):0.###}, λ {s.magnifyLambda:0.###}), {(f.smoothed != null ? $"jagged lines kept small {jagged} blocks, " : "")}{(patterned > 0 ? $"fine patterns {patterned} blocks, " : "")}{(askedCount > 0 ? $"asked by retouch {askedCount} blocks, " : "")}{(repaired > 0 ? $"compression damage {repaired} blocks, " : "")}shrink fallback {fallback}/{shrunk}, shares split {splitDests} of {totalShares} (max into one block {maxIn})");
        }
    }
}
