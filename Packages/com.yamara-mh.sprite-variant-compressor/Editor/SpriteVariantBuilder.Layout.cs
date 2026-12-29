using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SpriteVariantCompressor.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    // 並べ方 (ダイシングの大きさ・境目) を選ぶ
    public static partial class SpriteVariantBuilder
    {
        /// <summary>
        /// インデックスの並べ方を決める: 詰めない (画像はそのまま、メッシュだけ区間ごと) か、帯の高さいくつで詰めるか。
        /// 自動なら「インデックスの容量 + Sprite の容量 + 描く画素数 × 0.5 B」が一番小さいもの。
        /// </summary>
        /// <param name="fixX">縦の対称線 (画素 x の相手 = fixX − x。-1 = なし)。対称線の手前の格子と、それを反転した向こう側の格子でブロックを並べる候補を作る。</param>
        /// <param name="fixY">横の対称線。</param>
        /// <summary>線対称で象限ごとに反転して共有する並びを、ほかの並びより優先する容量の幅 (割合)。</summary>
        const double StrictMirrorBias = 0.01;

        /// <summary>描く画素 1 つを容量に換算した重み (並べ方を比べるとき。「描く画素数 × 0.5 B」)。</summary>
        const double DrawPxBytes = 0.5;

        /// <summary>最適加工の仕上げのあと、並べ方を探し直す (false = 仕上げの前と同じ大きさ・境目で作り直すだけ)。</summary>
        internal static bool s_relayoutSearch = false;

        static ulong HashOf(Color32[][] work)
        {
            var part = new ulong[work.Length];
            System.Threading.Tasks.Parallel.For(0, work.Length, k =>
            {
                ulong x = 14695981039346656037UL;
                foreach (var c in work[k]) x = (x ^ (uint)(c.r | c.g << 8 | c.b << 16 | c.a << 24)) * 1099511628211UL;
                part[k] = x;
            });
            ulong r = 14695981039346656037UL;
            foreach (ulong x in part) r = (r ^ x) * 1099511628211UL;
            return r;
        }

        static void ChooseLayout(Color32[][] work, int w, int h, SpriteVariantBuildSettings settings, System.Text.StringBuilder log,
            out DiceLayout diceOut, out int[] meshRectsOut, int fixX, int fixY, bool[][] variantDiff, float[][] variantResidual, out string gridNoteOut,
            DiceLayout reuse = null, PaletteUnits units = null)
        {
            // 中の関数 (TryBlock) から書けるように、結果は一度ローカルに持つ
            DiceLayout dice = null;
            int[] meshRects = null;
            string gridNote = null;
            diceOut = null;
            meshRectsOut = null;
            gridNoteOut = null;
            if (settings.meshType == SVCMeshType.FullRect)
            {
                log.AppendLine("  layout: full rect (not packed)");
                return;
            }

            // 描き戻した誤差で拡大・縮小を選び直す (2 回作る) ときの、1 回目の記録・2 回目の指定
            var mfb = MeasuredRefine.Current;
            bool pinned = mfb != null && !mfb.pass1 && mfb.block > 0;
            // 前の並べ方と同じ大きさ・境目・対称の扱い・縮小のありなしで作り直す (最適加工の仕上げで描き直したあと。探し直さない)
            var keep = !pinned && reuse != null ? reuse.MadeWith : null;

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

            // 単純な所を縮小して記録する (描くときに引き伸ばす。ポイントでは粗い画素のまま)
            bool shrink = settings.shrinkSimpleAreas && settings.AllowsScaledAreas;
            bool mirror = fixX >= 0 || fixY >= 0;

            double best = double.MaxValue;
            var notes = new List<string>();
            // 色違いごとのブロックを持つなら、詰める (詰めないと色違いごとのブロックを作れない)
            bool needDice = units != null || (variantDiff != null && variantDiff.Any(m => m.Any(v => v))) ||
                            (settings.magnifyComplexAreas && settings.AllowsScaledAreas);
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
                meshRectsOut = meshRects;
                return;
            }

            // 内訳の時間 (秒): 境目の見積もり・下ごしらえ・候補を実際に並べる
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double tRank = 0, tPrep = 0, tMake = 0;
            int nMade = 0;
            var pm = DiceLayout.Premultiplied(work, w, h);
            var any = DiceLayout.Occupancy(work, w, h);
            // 同じ画像なら、前に作ったときの下ごしらえと判定を使い回す
            DiceLayout.ShareCache shareCache = null;
            ulong workHash = mfb != null ? HashOf(work) : 0;
            if (mfb == null || !mfb.shareCaches.TryGetValue(workHash, out shareCache)) shareCache = new DiceLayout.ShareCache();
            if (mfb != null) mfb.shareCaches[workHash] = shareCache;
            int fb = SVCFormats.Block(fmt);
            int hGrid = settings.ownPieces != null ? Math.Min(h, settings.ownPiecesFrom) : h; // 格子で分ける高さ (上に並べた専用のブロックは、そのまま区間にする)
            bool usedMirror = false, usedStrict = false;
            var triedCells = new HashSet<int>();
            void TryBlock(int b)
            {
                if (b >= h && settings.diceBlockSize == 0) return;
                if (!triedCells.Add(DiceLayout.CellSize(b, fb))) return;
                int B = DiceLayout.CellSize(b, fb) - DiceLayout.Pad;
                // ブロックの境目の位置: だいたいの容量で総当たりし、一番良いもの (線対称なら対称線に合わせたものと、合わせないもの) を実際に作って比べる
                var offs = new List<(int gx, int gy, bool mir)>();
                int Bc = DiceLayout.CellSize(b, fb) - DiceLayout.Pad;
                // 見積もりは大まかなので、上位いくつか (探索品質に応じて 1〜3) と、探さないときの位置も実際に作って比べる
                int real = settings.GridSearchQ > 0 ? 1 + (int)Math.Round(settings.GridSearchQ * 4) : 1;
                void AddTop(List<(int gx, int gy, double cost)> rank, bool mir)
                {
                    foreach (var r in rank.Take(real))
                        if (!offs.Any(o => o.gx == r.gx && o.gy == r.gy && o.mir == mir))
                            offs.Add((r.gx, r.gy, mir));
                }

                double t0 = clock.Elapsed.TotalSeconds;
                if (pinned)
                {
                    // 2 回目: 1 回目と同じ境目 (描き戻した誤差はその境目のブロックごとに測った)
                    offs.Add((mfb.gridX, mfb.gridY, mfb.mirror));
                }
                else if (keep != null)
                    offs.Add((keep.gridX, keep.gridY, keep.mirrorX >= 0 || keep.mirrorY >= 0));
                else
                {
                    if (mirror && settings.reuseBlocks)
                    {
                        AddTop(DiceLayout.RankOffsets(pm, any, w, hGrid, b, fb, bpp, true, settings.ReuseTolRms, fixX, fixY, settings.GridSearchQ, shrink), true);
                        if (settings.GridSearchQ > 0) AddTop(DiceLayout.RankOffsets(pm, any, w, hGrid, b, fb, bpp, true, settings.ReuseTolRms, fixX, fixY, 0f, shrink), true);
                    }

                    AddTop(DiceLayout.RankOffsets(pm, any, w, hGrid, b, fb, bpp, settings.reuseBlocks, settings.ReuseTolRms, -1, -1, settings.GridSearchQ, shrink), false);
                    if (settings.GridSearchQ > 0 && !offs.Any(o => o.gx == 0 && o.gy == 0 && !o.mir)) offs.Add((0, 0, false));
                }
                tRank += clock.Elapsed.TotalSeconds - t0;
                DiceLayout bestHere = null;
                double bestHereCost = double.MaxValue;
                bool bestHereMir = false, bestHereStrict = false;
                var p = new DiceLayout.Params
                {
                    mirrorAreaH = settings.mirrorAreaH,
                    fixedFrom = settings.ownPieces != null ? settings.ownPiecesFrom : 0, fixedPieces = pinned && mfb.ownPieces != null ? mfb.ownPieces : settings.ownPieces, fixedScale = pinned ? mfb.ownScale : null,
                    requestedBlock = b, formatBlock = fb, bitsPerPixel = bpp, share = settings.reuseBlocks, tolerance = settings.ReuseTolRms,
                    noiseTolerance = settings.noiseTolerance, shiftShare = settings.shiftShare, mirrorDiffTolerance = settings.mirrorDeltaE, shareDeltaE = settings.shareDeltaE, shareByLines = settings.shareByLines, shareClumpTolerance = settings.shareClumpTolerance, shareLooseness = settings.shareLooseness, shrinkDeltaE = settings.shrinkDeltaE, shrinkMaxInfo = settings.shrinkMaxInfo < SpriteVariantBuildSettings.ShrinkInfoOff ? settings.shrinkMaxInfo : -1f, point = settings.filterMode == SVCFilter.Point, sameSpotTolerance = settings.sameSpotDeltaE,
                    // 拡大は描き戻した誤差で選んだブロックだけ (1 回目は拡大なし、2 回目は誤差で選んだブロック)
                    magnifyFactor = settings.MagnifyFactorFor(B),
                    magnifyPick = pinned ? mfb.mag : null,
                    noShrink = pinned ? mfb.noShrink : null,
                    picks = pinned ? mfb.picks : null,
                    variantDiff = variantDiff, variantResidual = variantResidual, units = units, pm = pm, cache = shareCache,
                    edits = settings.ownEdits != null && settings.ownEdits.Count > 0 ? (settings.blockEdits ?? new List<SVCBlockEdit>()).Concat(settings.ownEdits).ToList() : settings.blockEdits,
                };
                // 境目の位置の候補はそれぞれ別に作れるので、並列に作る (結果は候補の順に比べるので、並列でなくても同じ)。
                // 診断を取るときは順に作る
                // 縮小するときは、縮小しないものも同じ境目の候補で試す (縮小すると共有の列が分かれて、別の境目で縮小しない方が小さいことがある)
                var trials = offs.SelectMany(o => o.mir ? pinned ? new[] { (o.gx, o.gy, true, mfb.mirrorStrict) } : keep != null ? new[] { (o.gx, o.gy, true, keep.mirrorStrict) }
                            : new[] { (o.gx, o.gy, true, true), (o.gx, o.gy, true, false) }
                        : new[] { (o.gx, o.gy, false, false) })
                    .SelectMany(tr => keep != null ? new[] { (tr.Item1, tr.Item2, tr.Item3, tr.Item4, shrink && keep.shrinkTolerance >= 0) }
                        : shrink && !pinned ? new[] { (tr.Item1, tr.Item2, tr.Item3, tr.Item4, true), (tr.Item1, tr.Item2, tr.Item3, tr.Item4, false) }
                        : new[] { (tr.Item1, tr.Item2, tr.Item3, tr.Item4, shrink) }).ToList();
                var made = new DiceLayout[trials.Count];
                // 境目を決め打ちするときは、縮小しないもの (下で、縮小したものと比べる) も同時に作る
                DiceLayout pinnedPlain = null;
                bool withPlain = shrink && pinned && trials.Count == 1 && DiceLayout.ShareDiag == null;
                // 並べ方によらない下ごしらえは、並列に作り始める前に済ませる (中で並列に計算する。候補どうしで待ち合わせると 1 スレッドになる)
                t0 = clock.Elapsed.TotalSeconds;
                if (settings.reuseBlocks && (trials.Count > 1 || withPlain))
                {
                    var q = p.Clone();
                    q.prepareOnly = true;
                    q.shrinkTolerance = shrink ? 0f : -1f;
                    DiceLayout.Create(work, w, h, q);
                }

                tPrep += clock.Elapsed.TotalSeconds - t0;
                t0 = clock.Elapsed.TotalSeconds;
                nMade += trials.Count;

                void MakeTrial(int i)
                {
                    bool plain = i >= trials.Count;
                    var (gx, gy, mir, strict, sh) = trials[plain ? 0 : i];
                    var q = p.Clone();
                    q.gridX = gx;
                    q.gridY = gy;
                    q.mirrorStrict = strict;
                    // 対称線に合わせた並びでは、対称な位置のブロックを先に共有の候補にする
                    q.mirrorX = mir ? fixX : -1;
                    q.mirrorY = mir ? fixY : -1;
                    q.shrinkTolerance = sh && !plain ? 0f : -1f;
                    var d = DiceLayout.Create(work, w, h, q);
                    if (plain) pinnedPlain = d;
                    else made[i] = d;
                }

                if (DiceLayout.ShareDiag != null)
                    for (int i = 0; i < trials.Count; i++) MakeTrial(i);
                else
                    System.Threading.Tasks.Parallel.For(0, trials.Count + (withPlain ? 1 : 0), MakeTrial);
                tMake += clock.Elapsed.TotalSeconds - t0;
                for (int ti = 0; ti < trials.Count; ti++)
                {
                    var (gx, gy, mir, strict, _) = trials[ti];
                    var d = made[ti];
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

                // 縮小したものと、しないもの (棚の余りで得にならないことがある) を比べる。
                // 境目を選ぶときは候補ごとに両方作っているので、境目を決め打ちするとき (描き戻した誤差で選ぶ 2 回目) だけ
                if (shrink && pinned && bestHere.Shrunk > 0)
                {
                    p.gridX = bestHere.gridX;
                    p.gridY = bestHere.gridY;
                    p.mirrorX = bestHereMir ? fixX : -1;
                    p.mirrorY = bestHereMir ? fixY : -1;
                    p.mirrorStrict = bestHereStrict;
                    p.shrinkTolerance = -1f;
                    var d = pinnedPlain ?? DiceLayout.Create(work, w, h, p);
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

            if (pinned)
            {
                if (mfb.mag == null)
                {
                    var rendered = mfb.rendered;
                    if (units != null && rendered != null)
                    {
                        MeasuredRefine.PlanOwnUnits(units, settings, rendered, log);
                        mfb.rendered = units.Covered(rendered, work); // 重ねた絵の下は、描かれないので比べない
                    }

                    MeasuredRefine.Plan(work, w, h, settings, mfb, fb, bpp, log);
                    mfb.rendered = rendered;
                }

                blocks = new[] { mfb.block };
            }
            else if (keep != null) blocks = new[] { keep.requestedBlock };

            foreach (int b in blocks) TryBlock(b);
            // 自動なら、一番良かった大きさのとなり (圧縮のブロック 1 つ分だけ大きい・小さい) も試す。決まった候補の間の大きさが良いことがある
            if (settings.diceBlockSize == 0 && dice != null && !pinned && keep == null)
            {
                for (int step = 0; step < 3; step++)
                {
                    int before = dice.block;
                    foreach (int c in new[] { dice.block + DiceLayout.Pad - fb, dice.block + DiceLayout.Pad + fb })
                        if (c - DiceLayout.Pad >= 8) TryBlock(c - DiceLayout.Pad);
                    if (dice.block == before) break; // となりの方が良ければ、さらにその先も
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

            log.AppendLine($"  layout: {(dice != null ? $"diced {dice.block}px grid {dice.gridX},{dice.gridY}, {dice.Count} quads ({dice.Reused} shared, {dice.Shrunk} shrunk, {dice.Magnified} magnified, {dice.MagnifiedShared} magnified shared, {dice.ShiftedShared} shifted, {dice.RegionShared} region, {dice.ShrunkShared} shrunk shared, {dice.VariantBlockCount} variant blocks) -> {dice.atlasWidth}x{dice.atlasHeight} fill {dice.PackFill:P0}" : "not packed")} (cost {string.Join(", ", notes)})");
            log.AppendLine($"  layout time: rank {tRank:F2}s, prepare {tPrep:F2}s, make {nMade} layouts {tMake:F2}s");
            if (mfb != null && mfb.pass1)
            {
                // 1 回目の並べ方を覚える (2 回目は同じ境目で、描き戻した誤差から選び直す)
                mfb.block = dice?.block ?? -1;
                if (dice != null)
                {
                    mfb.gridX = dice.gridX;
                    mfb.gridY = dice.gridY;
                    mfb.mirror = usedMirror;
                    mfb.mirrorStrict = usedStrict;
                    mfb.rects1 = dice.rects.Take(Math.Min(dice.Count, dice.unitFrom) * DiceLayout.Stride).ToArray();
                }
            }

            // 色違いなし: 詰めた結果、拡大した所が無く、1 枚のまま持つより得にならないなら、詰めない。
            // 不透明な絵を詰めても、のりしろの分だけ大きくなり、境目が増えるだけになる (1 枚のままなら元画像をそのまま圧縮したのと同じ大きさ)
            if (settings.noVariants && work.Length == 1 && dice != null && dice.Magnified == 0 && !(mfb != null && mfb.pass1) && (settings.blockEdits == null || settings.blockEdits.Count == 0))
            {
                var m = DiceLayout.MeshRects(work, w, h);
                double c = Cost(SVCFormats.Bytes(fmt, w, h), m.Length / DiceLayout.Stride, Area(m));
                double packed = Cost(SVCFormats.Bytes(fmt, dice.atlasWidth, dice.atlasHeight), dice.Count, Area(dice.rects));
                if (c <= packed)
                {
                    log.AppendLine($"  layout: not packed (cost {c:F0}, packed {packed:F0})");
                    dice = null;
                    meshRects = m;
                    gridNote = null;
                }
            }

            if (pinned)
            {
                mfb.rects2 = dice != null ? (int[])dice.rects.Clone() : null;
                mfb.work2 = work.Select(c => (Color32[])c.Clone()).ToArray();
                mfb.w2 = w;
                mfb.h2 = h;
            }

            // 2 回目の最初の並べ方は同じ画像から作るので、1 回目の最初の下ごしらえだけ残す
            if (dice?.MadeWith != null) dice.MadeWith.pm = null;
            if (dice?.MadeWith != null) dice.MadeWith.cache = null;
            BurstOps.Return(pm);
            if (mfb == null || !mfb.pass1 || reuse != null)
            {
                shareCache.Release();
                mfb?.shareCaches.Remove(workHash);
            }

            diceOut = dice;
            meshRectsOut = meshRects;
            gridNoteOut = gridNote;
        }
    }
}
