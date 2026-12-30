using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SpriteVariantCompressor.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    // インデックスのダイシング (区間・共有・縮小・拡大の記録とアトラスへの詰め込み)
    public static partial class SpriteVariantBuilder
    {
        /// <summary>
        /// インデックスのダイシング: 作業用の画像を高さ block の帯に分け、帯ごとに不透明な列の範囲 (区間) を画素単位で取り出す
        /// (block 未満のすき間はつなげる)。区間を上下左右 1px ののりしろ付きで 1 枚のアトラスに棚詰めする。
        /// 描くときは区間ごとに 1 つの四角形で元の位置に置く (頂点は区間 1 つに 4 つ)。
        /// 帯の高さ + のりしろ 2 は圧縮のブロックの倍数にそろえる。
        /// 「類似ブロックを共有する」なら、区間の中の block × block のブロック (境目は全体で共通の格子) のうち、周り 1px も含めて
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
            /// <summary>t: 線対称の許容度 (差のマップ) で共有したブロック。画質は共有元の画質を流用する。</summary>
            public const int RegionFlag = 1 << 28;
            /// <summary>共有の作業中の向きに付ける、線対称の許容度で共有した印。</summary>
            const int RegionShare = 16;
            /// <summary>左右の線対称で、反対側と違う塊にかからない範囲を、ブロックの境目に縛られずに反転して共有する。</summary>
            internal static bool WideMirror = true;
            // 共有元を横に 1 画素ずらして指す (並べ方を決める間だけの印): 手描きの左右で、対称線が所々 1 画素ずれている所を共有する
            const int ShiftLeft = 1 << 24, ShiftRight = 1 << 25, ShiftMask = ShiftLeft | ShiftRight;
            static int ShiftOf(int t) => (t & ShiftLeft) != 0 ? -1 : (t & ShiftRight) != 0 ? 1 : 0;

            public int block, atlasWidth, atlasHeight, workWidth, workHeight;
            /// <summary>元がアトラスに無く、共有をやめた共有先のブロックの数 (ブロックの指定のぶつかりなど)。</summary>
            public int DroppedShares;
            /// <summary>拡大記録の区間のテクセルを、エッジを保つ補間 (DCCI) で作る (false: 最小二乗 FitTexels)。</summary>
            public bool EdgeDirectedMagnify = true;
            /// <summary>補間しない (ポイント) で描く: 拡大記録の区間のテクセルを EPX (Scale2x) 式で作る (等倍では元の色、拡大すると斜めの輪郭がなめらか)。</summary>
            public bool PointMagnify;
            /// <summary>縮小したときの元の解像度 (拡大した区間のテクセルをここから作る)。null なら作業用の画像を引き伸ばす。</summary>
            internal DetailSource Detail;
            public int[] rects;
            /// <summary>使い回す色違い特有のブロックと、その最初の区間の番号 (絵の順。そのあとに 2 か所目からの四角形が続く)。</summary>
            internal PaletteUnits units;
            internal int unitFrom = int.MaxValue;
            /// <summary>診断用 (null 以外なら、線対称の並びで対称な相手と比べた値を書く)。</summary>
            public static System.Text.StringBuilder ShareDiag;
            /// <summary>診断: 共有の判定で引っかかった画素 (x, y, 色違い, 種類 1 = 辺 2 = 目立ち度, 値, まわりとの差, 不透明度 (こちら), 不透明度 (元))。</summary>
            public static List<(int x, int y, int k, int kind, float v, float con, float a1, float a2)> DiagPixels;
            /// <summary>拡大した元を指す共有するブロック (四角形) の数。</summary>
            public int MagnifiedShared;
            /// <summary>共有元を 1 画素ずらして指す共有のブロックの数。</summary>
            public int ShiftedShared;
            /// <summary>領域ごとの左右の共有で共有したブロックの数 (候補にした数。得にならず外れたものも含む)。</summary>
            public int RegionShared, ShrunkShared;
            /// <summary>作ったときの設定 (縮小した区間を等倍の区間の中から探して作り直すため)。</summary>
            internal Params MadeWith;
            public bool HasRegionShares => Enumerable.Range(0, Count).Any(r => (rects[r * Stride + 6] & RegionFlag) != 0);
            /// <summary>
            /// 区間ごとの描く色違い (ビット。0 = 全部)。null なら全部の区間が全部の色違い。色違いごとのブロックを作ったときだけ。
            /// </summary>
            public long[] masks;
            /// <summary>カラーシフト: 基準の絵の番号 (-1 = カラーシフトではない)。このビットが立っていない区間は、基準の絵に重ねて描く専用のブロック。</summary>
            public int baseBit = -1;
            public int variantCount;
            /// <summary>区間ごとの描く範囲 (x0, y0, w, h)。null = 区間の全部 (SvcSetData.diceClips)。</summary>
            public int[] clips;
            public const int MaxVariantBlocks = 20; // UV の整数部に色違いのビットを入れる (u・v に 10 ビットずつ)
            public bool HasMasks => masks != null;
            /// <summary>色違いごとのブロックの数。</summary>
            public int VariantBlockCount => masks == null ? 0 : masks.Count(m => m != 0 && (m & (m - 1)) == 0);
            public long MaskOf(int r) => masks == null || r < 0 || r >= masks.Length ? 0 : masks[r];
            /// <summary>頂点の印 (SvcSetData.VertexMask) のうち、バイリニアで描く四角形 (色違いの印は 20 ビットなので重ならない)。</summary>
            public const int BilinearBit = 1 << 30;
            /// <summary>区間ごとの、FSR 1 のセットでもバイリニアで描く印 (null = 無し。FilterChoice が決める)。</summary>
            public int[] bilinear;
            public static bool InMask(long mask, int k) => mask == 0 || ((mask >> k) & 1) != 0;

            /// <summary>縮小して記録した区間の数。</summary>
            public int Shrunk { get; private set; }
            public int Magnified { get; private set; }
            /// <summary>詰めたときの、アトラスのうち区間 (のりしろ込み) が占める割合。</summary>
            public float PackFill { get; private set; }

            /// <summary>
            /// 区間のアトラスでの大きさ (テクセル)。t の bit 4-15 = 幅、bit 16-27 = 高さ (0 = 区間の画素の数と同じ)。
            /// t の bit 0-2 = 向き、bit 3 = 共有 (ReuseFlag)。大きさを変えた区間の向きは 0。
            /// </summary>
            public static int TexW(int t, int w) => ((t >> 4) & 0xFFF) is int a && a != 0 ? a : w;
            public static int TexH(int t, int h) => ((t >> 16) & 0xFFF) is int a && a != 0 ? a : h;
            public const int SizeMask = 0x0FFFFFF0;
            public static bool Resized(int t) => (t & SizeMask) != 0;
            public const int MaxTexels = 0xFFF;
            public static int SizeBits(int ax, int ay, int w, int h) => (ax == w ? 0 : ax << 4) | (ay == h ? 0 : ay << 16);
            /// <summary>区間 r のテクセルの数と画素の数の比 (面積)。1 より小さい = 縮小、大きい = 拡大。</summary>
            public static double AreaRatio(int[] rects, int r)
            {
                int o = r * Stride;
                return (double)TexW(rects[o + 6], rects[o + 2]) * TexH(rects[o + 6], rects[o + 3]) / Math.Max(1, rects[o + 2] * rects[o + 3]);
            }

            /// <summary>縮小するときの解像度 (テクセル / 画素) の候補 (小さい順)。</summary>
            static readonly double[] ShrinkDensities = { 1 / 16.0, 1 / 12.0, 1 / 8.0, 1 / 6.0, 1 / 4.0, 1 / 3.0, 3 / 8.0, 1 / 2.0, 5 / 8.0, 3 / 4.0, 7 / 8.0 };

            /// <summary>
            /// 画素 n を解像度 d で記録するときのテクセルの数。縮小は、のりしろ 2 を足して圧縮のブロックの倍数になるまでの空きも使う
            /// (使わなくても容量は同じ)。画素の数以上になるなら n (そのまま)。拡大は n × d (四捨五入)。
            /// 半端な倍率のテクセルは、ポイントでは真下の画素、バイリニアでは境目に沿って 2 倍にした絵から取って描き戻しで補正する (ToAtlas)。
            /// </summary>
            internal static int Texels(int n, double d, int fb)
            {
                if (Math.Abs(d - 1) < 1e-9) return n;
                int m = CellSize((int)Math.Ceiling(n * d - 1e-6), fb) - Pad;
                if (d < 1) return m < n ? Math.Max(1, m) : n;
                int mg = Math.Max(n + 1, (int)Math.Round(n * d));
                return mg <= MaxTexels ? mg : n;
            }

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
                // 向きを元の画素の位置にしてから、テクセルの倍率 (大きさを変えた区間・拡大した元を指す共有) を掛ける
                var p = t == 0 ? new Vector2(u, v) : XfC(t, rects[o + 2], rects[o + 3], u, v);
                if (Resized(tt))
                    p = new Vector2(p.x * TexW(tt, rects[o + 2]) / rects[o + 2], p.y * TexH(tt, rects[o + 3]) / rects[o + 3]);
                return p + new Vector2(rects[o + 4], rects[o + 5]);
            }

            /// <summary>
            /// 描く四角形の頂点の UV 用: AtlasPoint を区間のアトラスの範囲の内側へ inset (テクセル) だけ寄せたもの (範囲の中を線形に縮める)。
            /// ポイント・のりしろ無しで、区間の端の画素が計算の誤差でとなりの区間を読まないように。
            /// </summary>
            public static Vector2 AtlasPointInset(int[] rects, int r, float x, float y, float inset)
            {
                var p = AtlasPoint(rects, r, x, y);
                if (inset <= 0) return p;
                int o = r * Stride;
                var a = AtlasPoint(rects, r, rects[o], rects[o + 1]);
                var b = AtlasPoint(rects, r, rects[o] + rects[o + 2], rects[o + 1] + rects[o + 3]);
                float Fit(float v, float lo, float hi)
                {
                    if (hi < lo) (lo, hi) = (hi, lo);
                    float w = hi - lo, e = Mathf.Min(inset, w * 0.25f);
                    return w <= 0 ? v : lo + e + (v - lo) * (w - 2 * e) / w;
                }

                return new Vector2(Fit(p.x, a.x, b.x), Fit(p.y, a.y, b.y));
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

            /// <summary>
            /// 区間の上下左右ののりしろの合計 (2 = 1px ずつ、4 = 2px ずつ (FSR 1)、0 = のりしろなし)。ビルドの最初に設定から決める
            /// (エディターのビルドは 1 つずつ動くので静的に持つ。ビルドの中の並列の処理は同じ値を読む)。
            /// のりしろはバイリニアでとなりの区間の色を拾わないためのもの。補間しない (Point) なら要らない。
            /// </summary>
            public static int Pad = 2;
            /// <summary>アトラスの幅を圧縮のブロックごとに全部試すか (色違いなし: 大きな区間が少しだけ並ぶ)。</summary>
            public static bool FineWidths;
            /// <summary>区間の内側の左上の、のりしろの分のずれ (0〜2)。</summary>
            public static int PadHalf => Pad / 2;

            /// <summary>のりしろを足して圧縮のブロックの倍数にそろえた、アトラスの棚の高さ。帯の高さはこれ − のりしろ。</summary>
            public static int CellSize(int requestedBlock, int formatBlock)
            {
                int b = Math.Max(1, formatBlock);
                return Math.Max(b, (requestedBlock + Pad + b - 1) / b * b);
            }

            /// <summary>区間の番号 (のりしろ込み)。使わない場所は -1。</summary>
            public int PieceAt(int ax, int ay) => _back[ay * atlasWidth + ax];

            /// <summary>記録のしかたを選んだ範囲 (作業用の画像の画素) と、アトラスでの大きさ。</summary>
            internal struct Pick
            {
                public int x0, y0, w, h, ax, ay;
            }

            /// <summary>レイアウトを作る設定。</summary>
            public sealed class Params
            {
                public int requestedBlock, formatBlock;
                /// <summary>インデックスの形式の 1 画素あたりのビット数 (共有・縮小が得かの判断に使う)。</summary>
                public float bitsPerPixel = 8;
                /// <summary>類似ブロックを共有する。</summary>
                public bool share;
                /// <summary>共有の許容誤差 (0〜0.15。色違いごと、周り 1px も含めた乗算済み RGBA。不透明の割合 × 不透明の RMS)。</summary>
                public float tolerance;
                /// <summary>共有: 色の差が激しい画素の許容割合。</summary>
                /// <summary>ノイズ許容度 (0〜1): 孤立した 1 画素の誤差を差し引く割合。</summary>
                public float noiseTolerance = 0.5f;
                /// <summary>対称な相手と比べるとき、共有元を横に 1 画素ずらしたものも試す。</summary>
                public bool shiftShare = true;
                /// <summary>線対称の許容度 (目立ち度の上限 ΔE): 反転して重ねた差がこれ以下の所を対称な位置で共有する (左右・上下)。0 で使わない。</summary>
                public float mirrorDiffTolerance = 20f;
                public float shareDeltaE = 15f; // 共有の許容誤差 (目立ち度の上限 ΔE)
                /// <summary>共有の判定を「線の途切れ・まとまった差」で行う (細かな差は見ない)。false = 画素ごとの見た目の差で。</summary>
                public bool shareByLines;
                /// <summary>まとまった差の許容度 (0〜1)・ずれと陰影の緩さ (0〜1)。</summary>
                public float shareClumpTolerance, shareLooseness;
                /// <summary>単純な所を縮小して記録するときの許容誤差 (引き伸ばしたときの RMS)。負なら縮小しない。</summary>
                public float shrinkTolerance = -1f;
                /// <summary>縮小: 色の差が激しい画素の許容割合。</summary>
                /// <summary>縮小: となりの画素との色の差 (ΔE) がこれを超える所は縮小しない (単色・なめらかなグラデーションだけ)。引き伸ばしたときの差もこれまで。</summary>
                public float shrinkDeltaE = 10f;
                /// <summary>縮小: 縮める向きの情報量 (InfoWindow 画素あたりの色の変化 ΔE) がこれを超える所は縮小しない (負 = 見ない)。</summary>
                public float shrinkMaxInfo = -1f;
                /// <summary>補間しない (ポイント): 引き伸ばした所は一番近いテクセルで描かれる。</summary>
                public bool point;
                /// <summary>拡大記録の倍率 (1.1〜2。テクセルの数 = 画素の数 × これ)。</summary>
                public double magnifyFactor = 2;
                /// <summary>描き戻した誤差で選んだ拡大 (画素ごと。bit 1 = 横、bit 2 = 縦)。null なら拡大しない (ブロックの指定を除く)。</summary>
                public byte[] magnifyPick;
                /// <summary>圧縮してみて選んだ、区間ごとの記録のしかた (ResolutionPick)。null なら無し。</summary>
                public List<Pick> picks;
                /// <summary>描き戻すと許容誤差を超えた縮小の所 (画素ごと)。ここにかかる区間は縮小しない。</summary>
                public bool[] noShrink;
                public float sameSpotTolerance = 15f; // 同一箇所の許容誤差 (目立ち度の上限 ΔE)
                public float[][] variantResidual; // 色違いごとの、ほかの色違いから予測した色との差 (画素ごと、0〜1)
                public List<SVCBlockEdit> edits; // ブロックごとの指定 (後の指定ほど優先)

                /// <summary>範囲にかかるブロックの指定の状態: 1 = する、−1 = しない、0 = 指定なし (後の指定ほど優先)。</summary>
                public int EditState(SVCEditKind kind, int x, int y, int cw, int ch, int variant = -1)
                {
                    if (edits == null) return 0;
                    for (int i = edits.Count - 1; i >= 0; i--)
                    {
                        var e = edits[i];
                        if (e == null || e.kind != kind || (variant >= 0 && e.variant != variant) || !e.Hits(x, y, cw, ch)) continue;
                        return e.on ? 1 : -1;
                    }

                    return 0;
                }

                public bool AnyEdit(SVCEditKind kind, bool on) => edits != null && edits.Any(e => e != null && e.kind == kind && e.on == on);
                /// <summary>ブロックの境目の位置 (境目 ≡ gridX, gridY (mod ブロックの一辺))。</summary>
                public int gridX, gridY;
                /// <summary>
                /// 対称線 (縦・横。画素 i の相手 = A − i。-1 = なし)。帯・ブロックの格子は、向こう側では手前を反転したものにする。あれば、対称な位置のブロックを
                /// 反転したもの (左右・上下・180°) を最初に共有の候補にする (4 つの象限で同じブロックを使える)。
                /// </summary>
                public int mirrorX = -1, mirrorY = -1;
                /// <summary>左右・上下の「線対称の許容度」での共有を、この高さより下だけにする (0 = 全部)。似た画像の共有で、上に並べた専用のブロックを、たまたま反対側にある別の場所の絵と共有しないように。</summary>
                public int mirrorAreaH;
                /// <summary>この高さから上は、格子で分けずに fixedPieces をそのまま区間にする (0 = 無し。カラーシフトの専用のブロック)。</summary>
                public int fixedFrom;
                /// <summary>
                /// そのまま区間にする範囲。それぞれに自分ののりしろを付けて圧縮のブロックの境目から置くので、となりの専用のブロック (絵の別の場所) と
                /// 同じ圧縮のブロックに入らない (入ると、かけ離れた色を 1 つのブロックで表すことになり、縁に白い点や色の付いた四角が出る)。
                /// </summary>
                public RectInt[] fixedPieces;
                /// <summary>カラーパレットの色違い特有のブロックの使い回し (null = しない)。共通のブロックのあとに重ねて描く。</summary>
                internal PaletteUnits units;
                /// <summary>fixedPieces ごとの拡大記録の倍率 (null・1 = そのまま)。</summary>
                public float[] fixedScale;
                /// <summary>
                /// 対称線があるとき、最初の象限 (対称線の手前) のブロックどうしは共有しない。最初の象限がそのままアトラスに入るので、
                /// ほかの象限は象限ごと反転した続きの共有 (帯ごとに 1 つの四角形) になる。
                /// </summary>
                public bool mirrorStrict;
                /// <summary>色違いごとの「絵が違う」画素 (作業用の画像の大きさ)。null なら色違いごとのブロックを作らない。</summary>
                public bool[][] variantDiff;
                /// <summary>Premultiplied(work) (無ければ作る)。</summary>
                public float[][] pm;
                /// <summary>並べ方の候補をいくつも作るときに使い回すもの (同じ pm・同じ設定のあいだ)。null なら使い回さない。</summary>
                /// <summary>並べ方によらない下ごしらえ (cache の比べる絵など) だけして、null を返す。</summary>
                public bool prepareOnly;
                public ShareCache cache;

                public Params Clone() => (Params)MemberwiseClone();
            }

            /// <summary>
            /// 並べ方の候補 (ブロックの大きさ・境目の位置・線対称に合わせるか) をいくつも作るとき、候補によらないものを使い回す:
            /// 比べるための絵 (透明な所を埋めたもの・ぼかしたもの)、差のマップの白い所、ブロックどうしの判定 (位置・向きが同じなら同じ結果)。
            /// </summary>
            public sealed class ShareCache
            {
                public float[][] cmp, cmpB, lab, con;
                public bool[] opqMask;
                public float[][] shrinkView; // ShrinkView(pm)

                /// <summary>大きな配列をプールに返す (もう使わないとき)。</summary>
                public void Release()
                {
                    foreach (var a in new[] { cmp, cmpB, lab, con, shrinkView }.Concat(new[] { mirrorVis.Values.ToArray(), mirrorRaw.Values.ToArray() }))
                        if (a != null) BurstOps.Return(a);
                    cmp = cmpB = lab = con = shrinkView = null;
                    mirrorVis.Clear();
                    mirrorRaw.Clear();
                    white.Clear();
                }

                public (int[] steepX, int[] steepY, int[] opaque, double[] stepX, double[] stepY)? steps; // となりとの色の差の累積和
                public (double[] x, double[] y, int[] opaque)? info; // 縮小の基準にする情報量の累積和 (横・縦)
                public readonly Dictionary<(bool vertical, int A, int shift), bool[]> white = new Dictionary<(bool, int, int), bool[]>();
                public readonly Dictionary<(bool vertical, int A, int shift), float[]> mirrorVis = new Dictionary<(bool, int, int), float[]>(); // 反転して重ねた差の目立ち度
                public readonly Dictionary<(bool vertical, int A, int shift), float[]> mirrorRaw = new Dictionary<(bool, int, int), float[]>(); // 同じく割り引かない ΔE
                public readonly System.Collections.Concurrent.ConcurrentDictionary<(int B, int dx, int dy, int sx, int sy, int t), bool> close =
                    new System.Collections.Concurrent.ConcurrentDictionary<(int, int, int, int, int, int), bool>();
                // 縮小した大きさ (ax, ay) で許容色変化量に収まるか
                public readonly System.Collections.Concurrent.ConcurrentDictionary<(int x, int y, int w, int h, int ax, int ay), bool> fits =
                    new System.Collections.Concurrent.ConcurrentDictionary<(int, int, int, int, int, int), bool>();
                public readonly System.Collections.Concurrent.ConcurrentDictionary<(int B, int x, int y), (float[] mean, float[] thumb, int opq, int part)> desc =
                    new System.Collections.Concurrent.ConcurrentDictionary<(int, int, int), (float[], float[], int, int)>();
                public readonly System.Collections.Concurrent.ConcurrentDictionary<(int B, int x, int y), List<(int i, int j)>> order = new System.Collections.Concurrent.ConcurrentDictionary<(int, int, int), List<(int i, int j)>>();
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
                int cell = CellSize(requestedBlock, fb), B = cell - Pad, E = B + 2;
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
                    foreach (var sp in spans) c += (sp.w + Pad) * CellSize(sp.h, fb) * bytesPx + SpriteQuadBytes;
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

                // 同じ容量なら位置の小さい順 (ConcurrentDictionary の並びは決まっていないので、そのままだとエディタを開き直すたびに結果が変わる)
                return memo.Select(kv => (kv.Key.ox, allOy[kv.Key.yi], kv.Value)).OrderBy(r => r.Item3).ThenBy(r => r.Item2).ThenBy(r => r.Item1).ToList();
            }

            /// <summary>
            /// 区間 (x0, 幅 spanW) の中の共有の列 runs (x0, ブロック数) のうち、どれを共有にすると区間全体が一番小さくなるかを決める
            /// (accepted に印)。共有の列 1 つ = 四角形 1 つ。共有しない所は、間の区間 (四角形 1 つ + 画素 + のりしろ 2 列) になる。
            /// 動的計画法で全体の一番良い組み合わせを選ぶ (となり合う共有どうしが互いを得に見せ合うことがない)。得の合計を返す。
            /// </summary>
            /// <param name="flats">縮小に任せるブロックの範囲 (x0, x1)。そこは共有しなくても別の区間になるので、間の区間の容量から除く。</param>
            /// <param name="forced">必ず共有にする列 (色違いを除いた共有: どのみち区間が分かれる所)。となりの列は、それが共有になる前提で得を測る。</param>
            static double AcceptRuns(List<(int x0, int m)> runs, int spanX0, int spanW, int B, int cell, double bytesPx, bool[] accepted,
                List<(int x0, int x1)> flats = null, bool[] forced = null)
            {
                bool Forced(int i) => forced != null && i >= 0 && i < forced.Length && forced[i];
                // 列 a と b の間 (a < i < b) に必ず共有にする列があれば、その間を飛ばせない
                bool Skips(int a, int b)
                {
                    for (int i = a + 1; i < b; i++)
                        if (Forced(i)) return true;
                    return false;
                }

                double Part(int width) => width <= 0 ? 0 : (width + (double)Pad) * cell * bytesPx + SpriteQuadBytes;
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
                    f[i] = Skips(-1, i) ? double.MaxValue : Piece(spanX0, runs[i].x0) + SpriteQuadBytes;
                    from[i] = -1;
                    for (int j = 0; j < i; j++)
                    {
                        if (f[j] == double.MaxValue || Skips(j, i)) continue;
                        double c = f[j] + Piece(runs[j].x0 + runs[j].m * B, runs[i].x0) + SpriteQuadBytes;
                        if (c < f[i])
                        {
                            f[i] = c;
                            from[i] = j;
                        }
                    }
                }

                double none = Piece(spanX0, spanX0 + spanW), best = Skips(-1, n) ? double.MaxValue : none;
                int last = -1;
                for (int i = 0; i < n; i++)
                {
                    if (f[i] == double.MaxValue || Skips(i, n)) continue;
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

                return best == double.MaxValue ? 0 : none - best;
            }

            /// <summary>
            /// 四角形 (大きさ sizes) を幅 binW に MaxRects で詰め、左下の位置を px, py に入れて高さを返す (入らなければ −1)。
            /// 一番下 (同じなら左) に置ける所に、order 0 = 高さ順・1 = 面積順に置いていく。
            /// </summary>
            internal static int PackMaxRects(IReadOnlyList<(int w, int h)> sizes, int binW, int order, int[] px, int[] py)
            {
                const int Inf = int.MaxValue / 4;
                var free = new List<(int x, int y, int w, int h)> { (0, 0, binW, Inf) };
                var idx = Enumerable.Range(0, sizes.Count);
                var ord = (order == 0 ? idx.OrderByDescending(i => sizes[i].h).ThenByDescending(i => sizes[i].w)
                    : idx.OrderByDescending(i => (long)sizes[i].w * sizes[i].h).ThenByDescending(i => sizes[i].h)).ToList();
                int used = 0;
                var add = new List<(int x, int y, int w, int h)>();
                foreach (int i in ord)
                {
                    var (sw, sh) = sizes[i];
                    int bx = -1, by = 0;
                    long bestTop = long.MaxValue;
                    foreach (var f in free)
                        if (f.w >= sw && f.h >= sh && ((long)f.y + sh < bestTop || ((long)f.y + sh == bestTop && f.x < bx)))
                        {
                            bestTop = (long)f.y + sh;
                            bx = f.x;
                            by = f.y;
                        }

                    if (bx < 0) return -1;
                    px[i] = bx;
                    py[i] = by;
                    used = Math.Max(used, by + sh);
                    // 置いた四角形と重なる空きを分ける
                    add.Clear();
                    for (int k = free.Count - 1; k >= 0; k--)
                    {
                        var f = free[k];
                        if (bx >= f.x + f.w || bx + sw <= f.x || by >= f.y + f.h || by + sh <= f.y) continue;
                        free.RemoveAt(k);
                        if (bx > f.x) add.Add((f.x, f.y, bx - f.x, f.h));
                        if (bx + sw < f.x + f.w) add.Add((bx + sw, f.y, f.x + f.w - bx - sw, f.h));
                        if (by > f.y) add.Add((f.x, f.y, f.w, by - f.y));
                        if (by + sh < f.y + f.h) add.Add((f.x, by + sh, f.w, f.y + f.h - by - sh));
                    }

                    // ほかの空きに含まれる空きは捨てる
                    bool In((int x, int y, int w, int h) a, (int x, int y, int w, int h) b) => a.x >= b.x && a.y >= b.y && a.x + a.w <= b.x + b.w && a.y + a.h <= b.y + b.h;
                    for (int k = 0; k < add.Count; k++)
                    {
                        var a = add[k];
                        bool inside = false;
                        foreach (var f in free)
                            if (In(a, f))
                            {
                                inside = true;
                                break;
                            }

                        for (int l = 0; l < add.Count && !inside; l++)
                            if (l != k && In(a, add[l]) && (!In(add[l], a) || l < k))
                                inside = true;
                        if (inside)
                        {
                            add.RemoveAt(k);
                            k--;
                        }
                    }

                    free.RemoveAll(f => add.Any(a => In(f, a)));
                    free.AddRange(add);
                }

                return used;
            }

            /// <summary>
            /// レイアウトを作る。帯 (境目 y ≡ gridY) ごとの区間を求め、共有・縮小・色違いごとのブロックを決めてアトラスに棚詰めする。
            /// </summary>
            public static DiceLayout Create(Color32[][] work, int w, int h, Params p)
            {

                int fb = Math.Max(1, p.formatBlock);
                int cell = CellSize(p.requestedBlock, fb);
                int block = cell - Pad;
                int B = block, E = B + 2;
                int gx = Mod(p.gridX, B), gy = Mod(p.gridY, B);
                var spans = Spans(work, w, p.fixedFrom > 0 ? Math.Min(h, p.fixedFrom) : h, block, block, gy, p.mirrorY);
                if (spans.Count == 0) throw new InvalidOperationException(SVCLoc.T("全画素が透明です", "All pixels are transparent"));
                var pm = p.pm ?? Premultiplied(work, w, h);
                double bytesPx = p.bitsPerPixel / 8.0;
                int KK = work.Length;

                // となりの画素 (横 = 右、縦 = 上) との色の差 (全色違い・乗算済み RGBA のどれかのチャンネルの最大) と、その累積和
                // (縮小はその向きの差が「許容色変化量」以下の所だけ、拡大は差の平均 = 情報量が多い所。横・縦それぞれ)
                int pw = w + 1;
                // 縮小の判定で「急な色の変わり目」とみなす、となりとの ΔE (許容色変化量の何倍か)。手描きの陰影の
                // 細かなむらは縮小できるよう、許容色変化量より大きくする (変わり目が大きすぎる所は、引き伸ばしたときの誤差の判定で外れる)
                const float SteepFactor = 2f;
                int[] steepXPre = null, steepYPre = null, opaquePre = null;
                double[] stepXPre = null, stepYPre = null;
                bool needSteps = p.shrinkTolerance >= 0 || p.AnyEdit(SVCEditKind.Shrink, true) || p.AnyEdit(SVCEditKind.Magnify, true);
                // 縮小できるかを調べる絵: 見分けにくいノイズを除いたもの (ポイントでは粗い画素がそのまま見えるので、元のまま)
                var spm = !needSteps || p.point ? pm : p.cache?.shrinkView ?? ShrinkView(pm, w, h, p.shrinkDeltaE);
                if (p.prepareOnly && needSteps && !p.point && p.cache != null) p.cache.shrinkView = spm;
                if (needSteps && p.cache?.steps != null) (steepXPre, steepYPre, opaquePre, stepXPre, stepYPre) = p.cache.steps.Value;
                else if (needSteps)
                {
                    // 縮小の判定用: となりとの ΔE (x = 横、y = 縦)、情報量用: チャンネルごとの差 (z = 横、w = 縦)。どちらも全色違いの最大
                    var step = BurstOps.Rent(w * h * 4);
                    Array.Clear(step, 0, step.Length);
                    for (int k = 0; k < KK; k++)
                    {
                        var lb = LabPremulImage(spm[k]);
                        ViewBurst.Steps(lb, pm[k], w, h, AlphaDE, step);
                        BurstOps.Return(lb);
                    }

                    float steepDE = SteepFactor * p.shrinkDeltaE;
                    steepXPre = new int[pw * (h + 1)];
                    steepYPre = new int[pw * (h + 1)];
                    opaquePre = new int[pw * (h + 1)];
                    stepXPre = new double[pw * (h + 1)];
                    stepYPre = new double[pw * (h + 1)];
                    for (int y = 0; y < h; y++)
                    {
                        int rsx = 0, rsy = 0, ro = 0;
                        double rvx = 0, rvy = 0;
                        for (int x = 0; x < w; x++)
                        {
                            int i = y * w + x;
                            bool op = false;
                            foreach (var f in pm) op |= f[i * 4 + 3] > 0;
                            if (step[i * 4] > steepDE) rsx++;
                            if (step[i * 4 + 1] > steepDE) rsy++;
                            if (op)
                            {
                                ro++;
                                rvx += step[i * 4 + 2];
                                rvy += step[i * 4 + 3];
                            }

                            int o = (y + 1) * pw + x + 1;
                            steepXPre[o] = steepXPre[o - pw] + rsx;
                            steepYPre[o] = steepYPre[o - pw] + rsy;
                            opaquePre[o] = opaquePre[o - pw] + ro;
                            stepXPre[o] = stepXPre[o - pw] + rvx;
                            stepYPre[o] = stepYPre[o - pw] + rvy;
                        }
                    }

                    BurstOps.Return(step);
                    if (p.prepareOnly) p.cache.steps = (steepXPre, steepYPre, opaquePre, stepXPre, stepYPre);
                }

                (int x0, int y0, int x1, int y1) Clip(int x, int y, int cw, int ch) =>
                    (Math.Max(0, x), Math.Max(0, y), Math.Min(w, x + cw), Math.Min(h, y + ch));
                int SumI(int[] pre, int a0, int b0, int a1, int b1) => pre[b1 * pw + a1] - pre[b0 * pw + a1] - pre[b1 * pw + a0] + pre[b0 * pw + a0];
                // 範囲にその向きの急な色の変わり目が無い (単色・なめらかなグラデーション)
                bool SmoothIn(int[] pre, int x, int y, int cw, int ch)
                {
                    if (pre == null) return true;
                    var (a0, b0, a1, b1) = Clip(x, y, cw, ch);
                    return a1 <= a0 || b1 <= b0 || SumI(pre, a0, b0, a1, b1) == 0;
                }

                // 縮小の情報量の基準: なだらかなグラデーションは、縮小しても画素の誤差は許容誤差に収まるが、テクセルが引き伸ばされる分、
                // 圧縮でできた色の段が太くなって目立つ。縮める向きの色の変化が多い所を、縮小から外す
                (double[] x, double[] y, int[] opaque)? infoPre = null;
                if (needSteps && p.shrinkMaxInfo >= 0)
                {
                    infoPre = p.cache?.info ?? InfoPrefix(spm, w, h);
                    if (p.prepareOnly && p.cache != null) p.cache.info = infoPre;
                }

                bool PlainEnough(bool alongX, int x, int y, int cw, int ch)
                {
                    if (infoPre == null) return true;
                    var (a0, b0, a1, b1) = Clip(x, y, cw, ch);
                    if (a1 <= a0 || b1 <= b0) return true;
                    var (ix, iy, op) = infoPre.Value;
                    var pre = alongX ? ix : iy;
                    // 広い区間の中の一部だけに変化があるのを見落とさないよう、窓の大きさずつに分けて見る
                    int nx = Math.Max(1, (a1 - a0 + InfoWindow / 2) / InfoWindow), ny = Math.Max(1, (b1 - b0 + InfoWindow / 2) / InfoWindow);
                    for (int j = 0; j < ny; j++)
                        for (int i = 0; i < nx; i++)
                        {
                            int u0 = a0 + (a1 - a0) * i / nx, u1 = a0 + (a1 - a0) * (i + 1) / nx, v0 = b0 + (b1 - b0) * j / ny, v1 = b0 + (b1 - b0) * (j + 1) / ny;
                            int n = SumI(op, u0, v0, u1, v1);
                            if (n == 0) continue;
                            double s = pre[v1 * pw + u1] - pre[v0 * pw + u1] - pre[v1 * pw + u0] + pre[v0 * pw + u0];
                            if (s * InfoWindow > p.shrinkMaxInfo * n) return false;
                        }

                    return true;
                }

                bool SmoothX(int x, int y, int cw, int ch) => SmoothIn(steepXPre, x, y, cw, ch) && PlainEnough(true, x, y, cw, ch);
                bool SmoothY(int x, int y, int cw, int ch) => SmoothIn(steepYPre, x, y, cw, ch) && PlainEnough(false, x, y, cw, ch);


                // ---- 共有するブロックを探す
                // 共有の列 (x0, y0, ブロック数, 元の列の左端 (sx, sy), 向き)。元はアトラスに入るブロックが横に続いたもの
                var shares = new List<(int x0, int y0, int m, int sx, int sy, int t, int exc)>(); // exc = 共有しない色違い (ビット。その色違いは共有先に専用のブロックを置く)
                int shiftedShares = 0;
                // 左右の対称な位置の範囲をそのまま反転して指す区間 (ブロックの幅の倍数でなくてよい)。sx = 元の範囲の左端 (同じ高さ)。spans からは除いてある
                var wide = new List<(int x0, int y0, int w, int h, int sx)>();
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
                    float tol = Mathf.Clamp(p.tolerance, 0f, 0.15f);
                    int NT = B % 2 == 0 ? 4 : 3;
                    var cuts = NT == 4 ? new[] { -1, B / 4, B / 2, B - B / 4, B + 1 } : new[] { -1, (B + 1) / 3, B - (B + 1) / 3, B + 1 };
                    int CutOf(int v)
                    {
                        int c = 0;
                        while (c < NT - 1 && v >= cuts[c + 1]) c++;
                        return c;
                    }

                    (float[] mean, float[] thumb, int opq, int part) Describe(int x0, int y0)
                    {
                        if (p.cache == null) return DescribeCore(x0, y0);
                        if (p.cache.desc.TryGetValue((B, x0, y0), out var hit)) return hit;
                        var r = DescribeCore(x0, y0);
                        p.cache.desc[(B, x0, y0)] = r;
                        return r;
                    }

                    var cutAt = Enumerable.Range(-1, E).Select(CutOf).ToArray();
                    var blockFlags = new byte[E * E];
                    var farSum = new float[E * E];
                    var farKeys = new ulong[E * E];
                    unsafe (float[] mean, float[] thumb, int opq, int part) DescribeCore(int x0, int y0)
                    {
                        var mean = new float[KK * 4];
                        var thumb = new float[NT * NT * KK * 4];
                        Array.Clear(blockFlags, 0, blockFlags.Length);
                        fixed (float* pme = mean, pt = thumb)
                        fixed (byte* pf = blockFlags)
                        fixed (int* pc = cutAt)
                            for (int k = 0; k < KK; k++)
                                fixed (float* pp = pm[k])
                                {
                                    var c = new DiceBurst.BlockCtx
                                    {
                                        pm = (Unity.Mathematics.float4*)pp, mean = (Unity.Mathematics.float4*)pme + k, thumb = (Unity.Mathematics.float4*)pt + k, flags = pf, cut = pc,
                                        w = w, h = h, x0 = x0, y0 = y0, E = E, NT = NT, stride = KK,
                                    };
                                    DiceBurst.DescF.Invoke(&c, 0);
                                }

                        for (int q = 0; q < mean.Length; q++) mean[q] /= E * E;
                        for (int cy = 0; cy < NT; cy++)
                            for (int cx = 0; cx < NT; cx++)
                            {
                                float area = (cuts[cx + 1] - cuts[cx]) * (cuts[cy + 1] - cuts[cy]);
                                for (int q = 0; q < KK * 4; q++) thumb[(cy * NT + cx) * KK * 4 + q] /= area;
                            }

                        // opq = 不透明度がある画素の数、part = 不透明度が 1 未満の画素 (比べる差と乗算済みの差が食い違いうる) の数。どれかの色違いで
                        int opq = 0, part = 0;
                        foreach (byte b in blockFlags)
                        {
                            opq += b & 1;
                            part += b >> 1;
                        }

                        return (mean, thumb, opq, part);
                    }

                    float CellArea(int cx, int cy) => (cuts[cx + 1] - cuts[cx]) * (cuts[cy + 1] - cuts[cy]);

                    List<(int i, int j)> FarFirst(int dx, int dy, float[] mean)
                    {
                        if (p.cache == null) return FarFirstCore(dx, dy, mean);
                        if (p.cache.order.TryGetValue((B, dx, dy), out var hit)) return hit;
                        var r = FarFirstCore(dx, dy, mean);
                        p.cache.order[(B, dx, dy)] = r;
                        return r;
                    }

                    unsafe List<(int i, int j)> FarFirstCore(int dx, int dy, float[] mean)
                    {
                        Array.Clear(farSum, 0, farSum.Length);
                        fixed (float* pme = mean, pf = farSum)
                            for (int k = 0; k < KK; k++)
                                fixed (float* pp = pm[k])
                                {
                                    var c = new DiceBurst.BlockCtx { pm = (Unity.Mathematics.float4*)pp, mean = (Unity.Mathematics.float4*)pme + k, far = pf, w = w, h = h, x0 = dx, y0 = dy, E = E };
                                    DiceBurst.FarF.Invoke(&c, 0);
                                }

                        // 差の大きい順 (同じなら前から)。0 以上の float はビットの並びも大小の順
                        for (int q = 0; q < farKeys.Length; q++) farKeys[q] = (ulong)~(uint)Unity.Mathematics.math.asint(farSum[q]) << 32 | (uint)q;
                        Array.Sort(farKeys);
                        var list = new List<(int i, int j)>(farKeys.Length);
                        foreach (ulong key in farKeys) list.Add(((int)(uint)key % E - 1, (int)(uint)key / E - 1));
                        return list;
                    }

                    // 目に見える境目を作らないための追加の条件 (全体の RMS が許容誤差以内でも):
                    //  ・ずれの平均 (ブロック全体が少し明るい・暗いなど、なだらかな所で四角く浮いて見える) が許容誤差の 1/3 以内
                    //  ・ふち (周り 1px と、その内側 1px) の RMS も許容誤差以内 (となりのブロックとの段差になる所)
                    //  どちらも色違い・チャンネルごと
                    const double BiasRatio = 1 / 3.0, EdgeRatio = 1.0;
                    // 1 画素ずれの判定: ずらした方の差の 2 乗和がずらさない方のこの割合未満なら、ずれているとみなす。
                    // ずらさない方の差が 1 画素あたりこれ以下 (平らな所など) なら見ない
                    const double MisalignRatio = 0.6, MisalignFloor = 0.0005;
                    // ずれの平均は 16 px 前後の範囲で見る (小さなブロックでは、ブロックの中だけの平均は細かな絵の違いで大きく揺れ、
                    // なだらかな所で四角く浮いて見える違いかどうかを表さない)。ブロックの周りを、元の周りと比べる
                    int biasR = B < 16 ? (16 - B + 1) / 2 : 0;
                    int edgeCount = E * E - Math.Max(0, B - 2) * Math.Max(0, B - 2);
                    double biasLimit = tol * BiasRatio * E * E + 1e-9;
                    // 透明な所も割合に含める: 誤差 = (不透明な画素の割合) × (不透明な画素の RMS)。
                    // 9 割が透明で残り 1 割に 30 % の誤差なら 3 %。2 乗の和で書くと、和 ≤ tol² × 4 × (全画素)² / (不透明な画素)
                    double LimitK(int opq) => (double)tol * tol * 4 * E * E * ((double)E * E / Math.Max(1, opq)) + 1e-9;
                    double EdgeLimitK(int opq) => (double)tol * tol * EdgeRatio * EdgeRatio * 4 * edgeCount * ((double)E * E / Math.Max(1, opq)) + 1e-9;
                    // ノイズ許容度: 拡縮した絵などで、色の変わり目に 1 画素だけ極端な誤差がぽつぽつ出るのを無視する。
                    // まわり 8 画素の誤差の最大より大きい分 (孤立した点の誤差) を、この割合だけ差し引く
                    float noise = Mathf.Clamp01(p.noiseTolerance);
                    // 1 画素の位置ずれを許す度合い (ノイズ許容度 50 % で全部): 手描きの左右や拡縮した絵では、線や色の変わり目が所々 1 画素ずれていて、
                    // 見た目は同じでも画素ごとの差が大きくなる。3x3 でぼかした絵どうしの差に寄せる
                    // (画素ごとにまわりで一番近い色を選ぶと、細かい模様ならどこでも合ってしまうので、ぼかして比べる)
                    float shiftT = Math.Min(1f, noise * 2);
                    // 比べるための絵 (色違いごと): RGB は乗算しない色、A は不透明度。完全に透明な画素の RGB は、まわりの不透明な色を
                    // 混ぜたもの (5x5、なければ 9x9 の不透明度で重みを付けた平均。それもなければ黒) で埋める。
                    // 片方だけ透明な画素どうしで、透明な側の色を「黒」として比べると、ふち (透明との境) が実際より大きく違って見えるため
                    float[] MakeCmp(float[] src0) => ViewBurst.Straight(src0, w, h);

                    // 並べ方の候補を並列に作るとき、最初の 1 つだけが作る (ほかは待って使う)
                    float[][] cmp, cmpB = null;
                    lock (p.cache ?? new object())
                    {
                        cmp = p.cache?.cmp;
                        if (cmp == null)
                        {
                            var c0 = new float[KK][];
                            for (int k = 0; k < KK; k++) c0[k] = MakeCmp(pm[k]);
                            cmp = c0;
                            if (p.cache != null) p.cache.cmp = cmp;
                        }

                        // 3x3 の平均でぼかした絵 (同じ形)
                        if (shiftT > 0)
                        {
                            cmpB = p.cache?.cmpB;
                            if (cmpB == null)
                            {
                                var c1 = new float[KK][];
                                for (int k = 0; k < KK; k++)
                                {
                                    var blur = BoxBlur(pm[k], w, h, 1);
                                    c1[k] = MakeCmp(blur);
                                    BurstOps.Return(blur);
                                }
                                cmpB = c1;
                                if (p.cache != null) p.cache.cmpB = cmpB;
                            }
                        }
                    }

                    // 比べるための絵の CIE L*a*b* (色違いごと。L, a, b, 不透明度)
                    float[][] lab;
                    lock (p.cache ?? new object())
                    {
                        lab = p.cache?.lab;
                        if (lab == null)
                        {
                            var l0 = new float[KK][];
                            for (int k = 0; k < KK; k++) l0[k] = LabImage(cmp[k]);
                            lab = l0;
                            if (p.cache != null) p.cache.lab = lab;
                        }
                    }

                    // 色の差 ΔE (不透明度で重み付け) の 2 乗。画像の外は透明
                    float De2(int k, int q1, int q2)
                    {
                        var f = lab[k];
                        float a1 = q1 >= 0 ? f[q1 * 4 + 3] : 0, a2 = q2 >= 0 ? f[q2 * 4 + 3] : 0;
                        if (a1 <= 0 && a2 <= 0) return 0;
                        return LabDiff2(q1 >= 0 ? f : null, q1 * 4, a1, q2 >= 0 ? f : null, q2 * 4, a2);
                    }

                    float diffDe2 = DiffColorDeltaE * DiffColorDeltaE, oppDe2 = OppositeColorDeltaE * OppositeColorDeltaE;
                    // 目立つ差: 共有して描かれる絵 (元) と本当の絵 (こちら) の目立ち度が、どの色違いのどの画素でも上限以下であること
                    float visT = Math.Max(0f, p.shareDeltaE), visT2 = visT * visT;
                    float[][] con;
                    lock (p.cache ?? new object())
                    {
                        con = p.cache?.con;
                        if (con == null)
                        {
                            var c0 = new float[KK][];
                            for (int k = 0; k < KK; k++) c0[k] = ContrastMap(lab[k], w, h);
                            con = c0;
                            if (p.cache != null) p.cache.con = con;
                        }
                    }

                    if (p.prepareOnly) return null;

                    // 違う色 (ΔE が DiffColorDeltaE を超える) と数えてよい画素の数: 16 x 16 の画素の 共有の許容誤差 %
                    // (面積の割合は 16 x 16 を基準にする。32 x 32 のブロックでも数は同じ = 割合は 4 倍厳しい)
                    int diffAllow = (int)Math.Floor(tol * AreaRef);

                    // 辺からの距離による重み (許容する差の倍率): ブロックの辺 (つなぎ目になる一番外の 1 列) は少し厳しく (EdgeStrictness 倍)、
                    // 中心ほど緩く (中心で CenterLooseness + 1 = 2 倍)。つなぎ目の段差は目立つが、中心の少しのずれ (線画・輪郭の 1〜2 画素のぶれなど) は目立ちにくい。
                    // 周り 1px (バイリニアののりしろ) は 1 倍
                    const float centerLoose = CenterLooseness;
                    var wTab = new float[E * E];
                    var invW2 = new float[E * E];
                    var nearR = new int[E * E];
                    var edgeTab = new bool[E * E]; // ブロックの辺 (一番外の 1 列): 割り引かない色の差でも調べる
                    {
                        float rm0 = Math.Max(1f, (B - 1) * 0.5f);
                        for (int jj = -1; jj <= B; jj++)
                            for (int ii = -1; ii <= B; ii++)
                            {
                                int qq = (jj + 1) * E + ii + 1;
                                bool rg = ii < 0 || jj < 0 || ii >= B || jj >= B;
                                int dd = rg ? -1 : Math.Min(Math.Min(ii, jj), Math.Min(B - 1 - ii, B - 1 - jj));
                                float uu = dd <= 0 ? 0f : Math.Min(1f, dd / rm0);
                                float ww0 = rg ? 1f : dd == 0 ? EdgeStrictness : 1f + centerLoose * uu;
                                wTab[qq] = ww0;
                                edgeTab[qq] = dd == 0;
                                invW2[qq] = 1f / (ww0 * ww0);
                                // 全く違う色の画素で、元のまわりに似た色を探す半径 (中心ほど広く: 緩さ 1 ごとに中心で 1 画素広く)
                                nearR[qq] = 1 + (int)Math.Floor(centerLoose * uu + 0.5f);
                            }
                    }
                    var diffCnt = new int[KK];
                    // 自然な見た目: まとまった差 (目立ち度が許容誤差の NaturalObjectFactor 倍を超える画素) の数と、つなぎ目で線が途切れる画素の数
                    var objCnt = new int[KK];
                    var seamCnt = new int[KK];
                    bool natural = p.shareByLines;
                    float clumpT = Mathf.Clamp01(p.shareClumpTolerance), looseT = Mathf.Clamp01(p.shareLooseness);
                    float objFactor = 1f + (NaturalObjectFactor - 1f) * clumpT, looseN = 1f + (NaturalLooseness - 1f) * looseT;
                    int objAllow = Math.Max(1, (int)Math.Round(NaturalObjectArea * clumpT * AreaRef));

                    // どれかの色違いで不透明な画素
                    var opqMask = p.cache?.opqMask;
                    if (opqMask == null)
                    {
                        opqMask = new bool[w * h];
                        for (int q = 0; q < w * h; q++)
                            for (int k = 0; k < KK; k++)
                                if (pm[k][q * 4 + 3] > 0)
                                {
                                    opqMask[q] = true;
                                    break;
                                }

                        if (p.cache != null) p.cache.opqMask = opqMask;
                    }

                    // 画素どうしの差 (チャンネルごと): RGB = 色の差 × 2 つの不透明度の平均、A = 不透明度の差。両方透明なら 0
                    void CDiff(float[][] img, int k, int x1, int y1, int x2, int y2, out float d0, out float d1, out float d2, out float d3)
                    {
                        bool in1 = x1 >= 0 && y1 >= 0 && x1 < w && y1 < h, in2 = x2 >= 0 && y2 >= 0 && x2 < w && y2 < h;
                        var f = img[k];
                        int o1 = (y1 * w + x1) * 4, o2 = (y2 * w + x2) * 4;
                        float a1 = in1 ? f[o1 + 3] : 0, a2 = in2 ? f[o2 + 3] : 0;
                        if (a1 <= 0 && a2 <= 0)
                        {
                            d0 = d1 = d2 = d3 = 0;
                            return;
                        }

                        float am = (a1 + a2) * 0.5f;
                        d0 = ((in1 ? f[o1] : 0) - (in2 ? f[o2] : 0)) * am;
                        d1 = ((in1 ? f[o1 + 1] : 0) - (in2 ? f[o2 + 1] : 0)) * am;
                        d2 = ((in1 ? f[o1 + 2] : 0) - (in2 ? f[o2 + 2] : 0)) * am;
                        d3 = a1 - a2;
                    }
                    var errBuf = new float[E * E * KK];
                    var opqBuf = new bool[E * E];
                    // ブロックの大きさによらないよう、16 px より大きいブロックは 16 px 前後の升目ごとにも許容誤差以内か調べる
                    // (大きなブロックの平均で、一部の大きな違いが薄まらないように)。升目はまわりと少し均す
                    int nSub = (B + 15) / 16;
                    int SubOf(int v) => Math.Min(nSub - 1, Math.Max(0, v) * nSub / B);
                    var subSum = new double[nSub * nSub];
                    var subCnt = new int[nSub * nSub];
                    var subOpq = new int[nSub * nSub];
                    var sumK = new double[KK];
                    var biasBuf = new double[KK * 4];
                    // dg != null なら診断: 打ち切らずに、各条件の値 (許容誤差と同じ単位: 全体・ふち・ずれの平均・升目) を dg に入れる
                    // 判定で見ない色違い (ビット。共有先でその色違いだけ絵が違い、専用のブロックを置くとき)
                    int closeSkip = 0;
                    bool Close(int dx, int dy, List<(int i, int j)> order, int sx, int sy, int t, double[] dg = null)
                    {
                        // 同じ位置・同じ向きの判定は、並べ方の候補によらず同じ結果 (診断のときは毎回計算する)
                        var key = (B, dx, dy, sx, sy, (t & 7) | (closeSkip << 3));
                        if (dg == null && p.cache != null && p.cache.close.TryGetValue(key, out bool hit)) return hit;
                        bool r = CloseCore(dx, dy, order, sx, sy, t, dg);
                        // 誤差は許容誤差以内でも、元を 1 画素ずらした方がずっと合うなら、共有すると線が 1 画素ずれて見えるので共有しない
                        if (r && dg == null && !natural && Misaligned(dx, dy, sx, sy, t)) r = false;
                        if (dg == null && p.cache != null) p.cache.close[key] = r;
                        return r;
                    }

                    // ブロック (周り 1px は含めない) の、元を (ox, oy) ずらしたときのぼかさない差の 2 乗和 (全色違い)
                    double RawSse(int dx, int dy, int sx, int sy, int t, int ox, int oy)
                    {
                        double sum = 0;
                        for (int j = 0; j < B; j++)
                            for (int i = 0; i < B; i++)
                            {
                                Xf(t, B, i, j, out int si, out int sj);
                                for (int k = 0; k < KK; k++)
                                {
                                    if ((closeSkip >> k & 1) != 0) continue;
                                    CDiff(cmp, k, dx + i, dy + j, sx + si + ox, sy + sj + oy, out float d0, out float d1, out float d2, out float d3);
                                    sum += (d0 * d0 + d1 * d1 + d2 * d2 + d3 * d3) * invW2[(j + 1) * E + i + 1];
                                }
                            }

                        return sum;
                    }

                    // 元を上下左右に 1 画素ずらした方が、ずらさないより大きく合う (線・輪郭が 1 画素ずれている)
                    bool Misaligned(int dx, int dy, int sx, int sy, int t)
                    {
                        double e0 = RawSse(dx, dy, sx, sy, t, 0, 0);
                        if (e0 <= MisalignFloor * B * B * KK) return false;
                        foreach (var (ox, oy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
                            if (RawSse(dx, dy, sx, sy, t, ox, oy) < e0 * MisalignRatio) return true;
                        return false;
                    }

                    bool CloseCore(int dx, int dy, List<(int i, int j)> order, int sx, int sy, int t, double[] dg)
                    {
                        // 早く打ち切るための上限 (不透明な画素の数の下限 max(こちら, 元) から)
                        int opqLow = Math.Max(Describe(dx, dy).opq, Describe(sx, sy).opq);
                        double boundK = dg != null ? double.MaxValue : LimitK(opqLow) / Math.Max(1e-3, 1 - noise); // 差し引いても (1 − noise) 倍は残る
                        // 全体の差だけで外れるもの (ほとんど) は、先に Burst で落とす
                        if (dg == null)
                            for (int k = 0; k < KK; k++)
                                if ((closeSkip >> k & 1) == 0 && PairSum(cmp[k], cmpB?[k], invW2, w, h, B, dx, dy, sx, sy, t, shiftT, boundK * 1.000001) > boundK * 1.000001) return false;
                        order ??= FarFirst(dx, dy, Describe(dx, dy).mean);
                        bool fail = false;
                        if (dg != null) Array.Clear(dg, 0, dg.Length);
                        Array.Clear(sumK, 0, KK);
                        Array.Clear(diffCnt, 0, KK);
                        Array.Clear(objCnt, 0, KK);
                        Array.Clear(seamCnt, 0, KK);
                        int opq = 0;
                        var bias = biasBuf;
                        Array.Clear(bias, 0, bias.Length);
                        foreach (var (i, j) in order)
                        {
                            Xf(t, B, i, j, out int si, out int sj);
                            int x1 = dx + i, y1 = dy + j, x2 = sx + si, y2 = sy + sj;
                            bool in1 = x1 >= 0 && y1 >= 0 && x1 < w && y1 < h, in2 = x2 >= 0 && y2 >= 0 && x2 < w && y2 < h;
                            int p1 = in1 ? y1 * w + x1 : -1, p2 = in2 ? y2 * w + x2 : -1;
                            bool o = (in1 && opqMask[p1]) || (in2 && opqMask[p2]);
                            opqBuf[(j + 1) * E + i + 1] = o;
                            if (o) opq++;
                            int q = ((j + 1) * E + i + 1) * KK;
                            for (int k = 0; k < KK; k++)
                            {
                                if ((closeSkip >> k & 1) != 0)
                                {
                                    errBuf[q + k] = 0;
                                    continue;
                                }

                                // 比べる差 (CDiff と同じ。範囲の判定を色違いごとにしないよう展開)
                                float v0 = 0, v1 = 0, v2 = 0, v3 = 0, e = 0;
                                var f = cmp[k];
                                float a1 = in1 ? f[p1 * 4 + 3] : 0, a2 = in2 ? f[p2 * 4 + 3] : 0;
                                if (a1 > 0 || a2 > 0)
                                {
                                    float am = (a1 + a2) * 0.5f;
                                    int o1 = p1 * 4, o2 = p2 * 4;
                                    v0 = ((in1 ? f[o1] : 0) - (in2 ? f[o2] : 0)) * am;
                                    v1 = ((in1 ? f[o1 + 1] : 0) - (in2 ? f[o2 + 1] : 0)) * am;
                                    v2 = ((in1 ? f[o1 + 2] : 0) - (in2 ? f[o2 + 2] : 0)) * am;
                                    v3 = a1 - a2;
                                    e = v0 * v0 + v1 * v1 + v2 * v2 + v3 * v3;
                                }

                                if (shiftT > 0)
                                {
                                    // 3x3 でぼかした絵どうしの差に寄せる (1 画素のずれ・点のノイズは小さくなり、陰影などの本当の違いは残る)
                                    var g = cmpB[k];
                                    float c1 = in1 ? g[p1 * 4 + 3] : 0, c2 = in2 ? g[p2 * 4 + 3] : 0;
                                    float eb = 0;
                                    if (c1 > 0 || c2 > 0)
                                    {
                                        float am = (c1 + c2) * 0.5f;
                                        int o1 = p1 * 4, o2 = p2 * 4;
                                        float b0 = ((in1 ? g[o1] : 0) - (in2 ? g[o2] : 0)) * am;
                                        float b1 = ((in1 ? g[o1 + 1] : 0) - (in2 ? g[o2 + 1] : 0)) * am;
                                        float b2 = ((in1 ? g[o1 + 2] : 0) - (in2 ? g[o2 + 2] : 0)) * am;
                                        float b3 = c1 - c2;
                                        eb = b0 * b0 + b1 * b1 + b2 * b2 + b3 * b3;
                                    }

                                    e += (eb - e) * shiftT;
                                }

                                bias[k * 4] += v0;
                                bias[k * 4 + 1] += v1;
                                bias[k * 4 + 2] += v2;
                                bias[k * 4 + 3] += v3;

                                errBuf[q + k] = e;
                                sumK[k] += e * invW2[q / KK];
                                if (sumK[k] > boundK) return false;

                                // 見た目の色の差 (ブロックの中だけ): 違う色 (ΔE > DiffColorDeltaE) の画素が許容誤差 % を超える、
                                // または全く違う色 (ΔE > OppositeColorDeltaE) で、元のまわり 8 画素にも似た色 (ΔE ≤ DiffColorDeltaE) が無い画素があれば共有しない
                                if (i < 0 || j < 0 || i >= B || j >= B) continue;
                                float d2 = De2(k, p1, p2);
                                float wq = wTab[q / KK];
                                if (natural)
                                {
                                    // 自然な見た目: 細かな差・陰影や色味のわずかな違いは無視する (つなぎ目の色のずれは、面に沿ってなじませる)。
                                    // 共有しないのは、(1) つなぎ目で線・輪郭が途切れる (辺の画素で、輪郭や模様の所なのに色が大きく違う)、
                                    // (2) まとまった差 (目立ち度が許容誤差の 2 倍を超える画素が、16 x 16 の面積で NaturalObjectArea 以上) があるとき
                                    if (p1 >= 0 && d2 > visT2 * wq * wq)
                                    {
                                        if (edgeTab[q / KK] && (con[k][p1] > NaturalLineContrast || (p2 >= 0 && con[k][p2] > NaturalLineContrast)))
                                        {
                                            seamCnt[k]++;
                                            if (seamCnt[k] > NaturalSeamAllow)
                                            {
                                                if (dg == null) return false;
                                                fail = true;
                                            }
                                        }

                                        float vn = VisibilityBoth(lab[k], p1, lab[k], w, h, x2, y2, x1, y1, con[k][p1]);
                                        if (vn > visT * objFactor * wq)
                                        {
                                            objCnt[k]++;
                                            if (objCnt[k] > objAllow)
                                            {
                                                if (dg == null) return false;
                                                fail = true;
                                            }
                                        }
                                    }

                                    continue;
                                }

                                // つなぎ目 (辺) は、割り引かない色の差で見る: 線画・輪郭が境目で途切れる・ずれるのは、輪郭の所でもよく目立つ
                                if (p1 >= 0 && EdgeRawCheck && edgeTab[q / KK] && d2 > visT2 * wq * wq)
                                {
                                    float sv = SeamVisibility(lab[k], p1, lab[k], w, h, x2, y2, con[k][p1]);
                                    if (sv > visT * wq)
                                    {
                                        if (dg == null) return false;
                                        if (dg.Length > 8) { dg[6]++; dg[8] = Math.Max(dg[8], sv / (visT * wq)); if (DiagPixels != null) DiagPixels.Add((x1, y1, k, 1, sv, con[k][p1], in1 ? lab[k][p1 * 4 + 3] : 0, in2 ? lab[k][p2 * 4 + 3] : 0)); }
                                        fail = true;
                                    }
                                }

                                if (p1 >= 0 && d2 > visT2 * wq * wq)
                                {
                                    // 位置のずれは、中心ほど広く許す (共有の中心の緩さ: 緩さ 1 ごとに中心で 1 画素広く。線・輪郭の 1〜2 画素のぶれ)
                                    float v = VisibilityBoth(lab[k], p1, lab[k], w, h, x2, y2, x1, y1, con[k][p1], nearR[q / KK]);
                                    if (v > visT * wq)
                                    {
                                        if (dg == null) return false;
                                        if (dg.Length > 8) { dg[7]++; dg[8] = Math.Max(dg[8], v / (visT * wq)); if (DiagPixels != null) DiagPixels.Add((x1, y1, k, 2, v, con[k][p1], in1 ? lab[k][p1 * 4 + 3] : 0, in2 ? lab[k][p2 * 4 + 3] : 0)); }
                                        fail = true;
                                    }
                                }

                                if (d2 <= diffDe2 * wq * wq) continue;
                                bool near = false;
                                int nr = nearR[q / KK];
                                if (d2 > oppDe2)
                                    for (int oy = -nr; oy <= nr && !near; oy++)
                                        for (int ox = -nr; ox <= nr && !near; ox++)
                                        {
                                            if (ox == 0 && oy == 0) continue;
                                            int nx = x2 + ox, ny = y2 + oy;
                                            int pn = nx >= 0 && ny >= 0 && nx < w && ny < h ? ny * w + nx : -1;
                                            near = De2(k, p1, pn) <= diffDe2;
                                        }

                                if (d2 > oppDe2 && !near)
                                {
                                    if (dg == null) return false;
                                    dg[5] = 1;
                                    fail = true;
                                }

                                diffCnt[k]++;
                                if (dg != null) dg[4] = Math.Max(dg[4], (double)diffCnt[k] / AreaRef);
                                if (diffCnt[k] > diffAllow)
                                {
                                    if (dg == null) return false;
                                    fail = true;
                                }
                            }
                        }

                        double biasLim = biasLimit;
                        if (biasR > 0)
                        {
                            Array.Clear(bias, 0, bias.Length);
                            int nWin = B + 2 * (biasR + 1);
                            for (int j = -1 - biasR; j <= B + biasR; j++)
                                for (int i = -1 - biasR; i <= B + biasR; i++)
                                {
                                    Xf(t, B, i, j, out int si, out int sj);
                                    for (int k = 0; k < KK; k++)
                                    {
                                        if ((closeSkip >> k & 1) != 0) continue;
                                        CDiff(cmp, k, dx + i, dy + j, sx + si, sy + sj, out float v0, out float v1, out float v2, out float v3);
                                        bias[k * 4] += v0;
                                        bias[k * 4 + 1] += v1;
                                        bias[k * 4 + 2] += v2;
                                        bias[k * 4 + 3] += v3;
                                    }
                                }

                            biasLim = tol * BiasRatio * nWin * nWin + 1e-9;
                        }

                        biasLim *= looseN; // 面のずれ・陰影の違いは、なじませで消える
                        foreach (double b in bias)
                        {
                            if (dg != null) dg[2] = Math.Max(dg[2], Math.Abs(b) / (biasLim / (tol * BiasRatio + 1e-12)) / BiasRatio);
                            if (Math.Abs(b) > biasLim)
                            {
                                if (dg == null) return false;
                                fail = true;
                            }
                        }

                        double limK = LimitK(opq), edgeLimK = EdgeLimitK(opq);
                        {
                            double l2 = looseN * looseN; // 2 乗和なので 2 乗
                            limK *= l2;
                            edgeLimK *= l2;
                        }
                        for (int k = 0; k < KK; k++)
                        {
                            if ((closeSkip >> k & 1) != 0) continue;
                            double sum = 0, edge = 0;
                            if (nSub > 1)
                            {
                                Array.Clear(subSum, 0, subSum.Length);
                                Array.Clear(subCnt, 0, subCnt.Length);
                                Array.Clear(subOpq, 0, subOpq.Length);
                            }

                            for (int j = 0; j < E; j++)
                                for (int i = 0; i < E; i++)
                                {
                                    float e = errBuf[(j * E + i) * KK + k];
                                    if (noise > 0 && e > 0)
                                    {
                                        float nmax = 0;
                                        for (int yy = Math.Max(0, j - 1); yy <= Math.Min(E - 1, j + 1); yy++)
                                            for (int xx = Math.Max(0, i - 1); xx <= Math.Min(E - 1, i + 1); xx++)
                                                if (xx != i || yy != j) nmax = Math.Max(nmax, errBuf[(yy * E + xx) * KK + k]);
                                        if (e > nmax) e -= noise * (e - nmax);
                                    }

                                    float ew = e * invW2[j * E + i];
                                    sum += ew;
                                    int bi2 = i - 1, bj2 = j - 1;
                                    if (bi2 <= 0 || bj2 <= 0 || bi2 >= B - 1 || bj2 >= B - 1) edge += e;
                                    if (nSub > 1)
                                    {
                                        int sc = SubOf(bj2) * nSub + SubOf(bi2);
                                        subSum[sc] += ew;
                                        subCnt[sc]++;
                                        if (opqBuf[j * E + i]) subOpq[sc]++;
                                    }
                                }

                            if (dg != null)
                            {
                                dg[0] = Math.Max(dg[0], Math.Sqrt(sum * opq) / (2.0 * E * E));
                                dg[1] = Math.Max(dg[1], Math.Sqrt(edge * opq / (4.0 * edgeCount * E * E)) / EdgeRatio);
                            }

                            if (sum > limK || edge > edgeLimK)
                            {
                                if (dg == null) return false;
                                fail = true;
                            }

                            if (nSub > 1)
                            {
                                // 升目の誤差² = 和 × 不透明の数 / (4 × 画素数²)。まわり (重み 辺 0.5・角 0.35) と均して、どれも許容誤差² 以内
                                double tol2 = (double)tol * tol * looseN * looseN + 1e-12;
                                for (int cy = 0; cy < nSub; cy++)
                                    for (int cx = 0; cx < nSub; cx++)
                                    {
                                        double acc = 0, wsum = 0;
                                        for (int yy = Math.Max(0, cy - 1); yy <= Math.Min(nSub - 1, cy + 1); yy++)
                                            for (int xx = Math.Max(0, cx - 1); xx <= Math.Min(nSub - 1, cx + 1); xx++)
                                            {
                                                int sc = yy * nSub + xx;
                                                if (subCnt[sc] == 0) continue;
                                                double wgt = xx == cx && yy == cy ? 1 : xx == cx || yy == cy ? 0.5 : 0.35;
                                                acc += wgt * subSum[sc] * subOpq[sc] / (4.0 * subCnt[sc] * subCnt[sc]);
                                                wsum += wgt;
                                            }

                                        if (dg != null && wsum > 0) dg[3] = Math.Max(dg[3], Math.Sqrt(acc / wsum));
                                        if (wsum > 0 && acc / wsum > tol2)
                                        {
                                            if (dg == null) return false;
                                            fail = true;
                                        }
                                    }
                            }
                        }

                        // なめらかな所の面のずれ: 画素ごとの差は小さくても、ブロックごと色・明るさがずれると、四角い継ぎはぎが見える
                        if (!fail && FlatShifted(dx, dy, sx, sy, t, visT))
                        {
                            if (dg == null) return false;
                            fail = true;
                        }

                        return !fail;
                    }

                    // なめらかな所の面のずれ (FlatShiftWindow 角の窓ごとの色の差の平均 (ΔE) が、許容誤差の FlatShiftRatio 倍を超える)。
                    // 窓の中の、共有先の模様の強さ (まわりとの差の平均) で割り引く (模様の上の面のずれは見えにくい)。
                    // 1 画素の位置ずれは窓の中で打ち消し合う (差の向きが逆) ので、線・輪郭のぶれでは外れない
                    float[] fsBuf = null;
                    bool FlatShifted(int dx, int dy, int sx, int sy, int t, float vis)
                    {
                        if (vis <= 0) return false;
                        int S = Math.Min(B, FlatShiftWindow), st = Math.Max(1, S / 2);
                        int n1 = B + 1;
                        fsBuf ??= new float[n1 * n1 * 5];
                        float lim = vis * FlatShiftRatio;
                        for (int k = 0; k < KK; k++)
                        {
                            if ((closeSkip >> k & 1) != 0) continue;
                            var f = lab[k];
                            var ck = con[k];
                            Array.Clear(fsBuf, 0, fsBuf.Length);
                            // 積分画像 (チャンネル: 重み, ΔL, Δa, Δb, 模様の強さ × 重み)
                            for (int j = 0; j < B; j++)
                                for (int i = 0; i < B; i++)
                                {
                                    Xf(t, B, i, j, out int si, out int sj);
                                    int x1 = dx + i, y1 = dy + j, x2 = sx + si, y2 = sy + sj;
                                    float wgt = 0, l = 0, a = 0, b = 0, c = 0;
                                    if (x1 >= 0 && y1 >= 0 && x1 < w && y1 < h && x2 >= 0 && y2 >= 0 && x2 < w && y2 < h)
                                    {
                                        int o1 = (y1 * w + x1) * 4, o2 = (y2 * w + x2) * 4;
                                        wgt = Math.Min(f[o1 + 3], f[o2 + 3]);
                                        l = (f[o2] - f[o1]) * wgt;
                                        a = (f[o2 + 1] - f[o1 + 1]) * wgt;
                                        b = (f[o2 + 2] - f[o1 + 2]) * wgt;
                                        c = ck[y1 * w + x1] * wgt;
                                    }

                                    int o = ((j + 1) * n1 + i + 1) * 5, oU = (j * n1 + i + 1) * 5, oL = ((j + 1) * n1 + i) * 5, oUL = (j * n1 + i) * 5;
                                    fsBuf[o] = wgt + fsBuf[oU] + fsBuf[oL] - fsBuf[oUL];
                                    fsBuf[o + 1] = l + fsBuf[oU + 1] + fsBuf[oL + 1] - fsBuf[oUL + 1];
                                    fsBuf[o + 2] = a + fsBuf[oU + 2] + fsBuf[oL + 2] - fsBuf[oUL + 2];
                                    fsBuf[o + 3] = b + fsBuf[oU + 3] + fsBuf[oL + 3] - fsBuf[oUL + 3];
                                    fsBuf[o + 4] = c + fsBuf[oU + 4] + fsBuf[oL + 4] - fsBuf[oUL + 4];
                                }

                            for (int y0 = 0; y0 + S <= B; y0 = y0 + S == B ? B : Math.Min(B - S, y0 + st))
                            for (int x0 = 0; x0 + S <= B; x0 = x0 + S == B ? B : Math.Min(B - S, x0 + st))
                            {
                                float Sum(int ch) => fsBuf[((y0 + S) * n1 + x0 + S) * 5 + ch] - fsBuf[(y0 * n1 + x0 + S) * 5 + ch]
                                                     - fsBuf[((y0 + S) * n1 + x0) * 5 + ch] + fsBuf[(y0 * n1 + x0) * 5 + ch];
                                float wsum = Sum(0);
                                if (wsum < S * S * 0.5f) continue;
                                float ml = Sum(1) / wsum, ma = Sum(2) / wsum, mb = Sum(3) / wsum, mc = Sum(4) / wsum;
                                float d = (float)Math.Sqrt(ml * ml + ma * ma + mb * mb) / (1f + mc / FlatShiftMaskDE);
                                if (d > lim) return true;
                            }
                        }

                        return false;
                    }

                    // 周り 1px のつながり: こちらの周り 1px と、元の周り 1px (向き t) の差の 2 乗和
                    double Ring(int dx, int dy, int sx, int sy, int t)
                    {
                        double sum = 0;
                        for (int k = 0; k < KK; k++) sum += RingSum(pm[k], w, h, B, dx, dy, sx, sy, t);
                        return sum;
                    }

                    // 共有先のブロックで、その色違いだけ絵が大きく違う色違い (ビット): 色違いごとのブロックにするのと同じ目安
                    // (違う画素が不透明な画素の 15 % 以上かつ 16 画素以上で、予測との差が同一箇所の許容誤差を超える。となりに寄せた緩い方)。
                    // その色違いは共有先に専用のブロックを置き、残りの色違いだけで共有を判定する
                    // (専用のブロックはどのみち要るので、残りの色違いの共通のブロックを、共有で代用して減らす)
                    int allVariants = (1 << KK) - 1;
                    var destAltCache = new Dictionary<(int, int), int>();
                    bool[][] destBlobs = null;
                    int DestAlt(int x0, int y0)
                    {
                        var vd = p.variantDiff;
                        if (vd == null || vd.Length != KK || KK < 2 || KK > MaxVariantBlocks) return 0;
                        if (destAltCache.TryGetValue((x0, y0), out int hit)) return hit;
                        int opqN = 0;
                        var cnt = new int[KK];
                        var sq = new double[KK];
                        for (int y = Math.Max(0, y0); y < Math.Min(h, y0 + B); y++)
                            for (int x = Math.Max(0, x0); x < Math.Min(w, x0 + B); x++)
                            {
                                int q = y * w + x;
                                if (!opqMask[q]) continue;
                                opqN++;
                                for (int k = 0; k < KK; k++)
                                {
                                    if (vd[k][q]) cnt[k]++;
                                    if (p.variantResidual != null) sq[k] = Math.Max(sq[k], p.variantResidual[k][q]);
                                }
                            }

                        int alt = 0;
                        for (int k = 0; k < KK; k++)
                            if (cnt[k] >= 16 && cnt[k] >= opqN * 0.15f * AreaRef / (B * B) && (p.variantResidual == null || sq[k] > p.sameSpotTolerance))
                                alt |= 1 << k;
                        // 明らかにものが違う塊が 1 画素でもかかる色違いも
                        destBlobs ??= ConfirmedVariantBlobs(vd, p.variantResidual, w, h, p.sameSpotTolerance);
                        for (int k = 0; k < KK; k++)
                        {
                            if ((alt >> k & 1) != 0) continue;
                            for (int y = Math.Max(0, y0); y < Math.Min(h, y0 + B) && (alt >> k & 1) == 0; y++)
                                for (int x = Math.Max(0, x0); x < Math.Min(w, x0 + B); x++)
                                    if (opqMask[y * w + x] && destBlobs[k][y * w + x])
                                    {
                                        alt |= 1 << k;
                                        break;
                                    }
                        }
                        for (int k = 0; k < KK; k++)
                        {
                            int st = p.EditState(SVCEditKind.VariantOwn, x0, y0, B, B, k);
                            if (st > 0) alt |= 1 << k;
                            else if (st < 0) alt &= ~(1 << k);
                        }

                        if (alt == allVariants) alt = 0;
                        destAltCache[(x0, y0)] = alt;
                        return alt;
                    }

                    // 共有できるか。全部の色違いで合わなければ、共有先で絵が違う色違いを除いて試す (exc = 除いた色違い)
                    bool CloseE(int dx, int dy, List<(int i, int j)> order, int sx, int sy, int t, out int exc)
                    {
                        exc = 0;
                        if (Close(dx, dy, order, sx, sy, t)) return true;
                        int alt = DestAlt(dx, dy);
                        if (alt == 0) return false;
                        closeSkip = alt;
                        bool r = Close(dx, dy, order, sx, sy, t);
                        closeSkip = 0;
                        if (r) exc = alt;
                        return r;
                    }

                    var uniqDesc = new List<(float[] mean, float[] thumb, int opq, int part)>();
                    // 元の候補 (uniq) の平均・縮小した絵を続けて並べたもの: 数が多いので、差が上限を超えるものは Burst でまとめて除く。
                    // 平均の差 = ずれの平均 (向きによらない) なので、ここで外れたものは Close でも外れる。
                    // Close は透明な所を埋めた差で比べる。乗算済みの差と食い違うのは不透明度が違う画素だけで、
                    // 1 画素あたり (乗算済みの差)² ≤ (比べる差)² + 9 (色違いごと)、チャンネルごとの差の和は 1 画素あたり 1 まで。
                    // 不透明度が 1 未満の画素の数 M で上限を広げる (どれも不透明なブロックどうしなら乗算済みの差そのもの。
                    // 上限は 7 倍: 乗算済みの差² ≤ 7 × 比べる差²)
                    int nearD = KK * 4, nearT = NT * NT * KK * 4, nearCount = 0;
                    float[] nearMean = new float[nearD * 256], nearThumb = new float[nearT * 256];
                    int[] nearOpq = new int[256], nearPart = new int[256], nearHits = new int[256 * 8];
                    // 向き t のときの、こちらの升目 c に当たる元の升目と、升目の面積
                    var nearMap = new int[8 * NT * NT];
                    var nearArea = new double[NT * NT];
                    for (int cy = 0; cy < NT; cy++)
                        for (int cx = 0; cx < NT; cx++)
                        {
                            nearArea[cy * NT + cx] = CellArea(cx, cy);
                            for (int t = 0; t < 8; t++)
                            {
                                Xf(t, NT, cx, cy, out int scx, out int scy);
                                nearMap[(t * NT + cy) * NT + cx] = scy * NT + scx;
                            }
                        }

                    unsafe int NearBlocks((float[] mean, float[] thumb, int opq, int part) self)
                    {
                        if (nearOpq.Length < uniqDesc.Count)
                        {
                            int cap = Math.Max(uniqDesc.Count, nearOpq.Length * 2);
                            Array.Resize(ref nearMean, cap * nearD);
                            Array.Resize(ref nearThumb, cap * nearT);
                            Array.Resize(ref nearOpq, cap);
                            Array.Resize(ref nearPart, cap);
                            nearHits = new int[cap * 8];
                        }

                        for (; nearCount < uniqDesc.Count; nearCount++)
                        {
                            var u = uniqDesc[nearCount];
                            Array.Copy(u.mean, 0, nearMean, nearCount * nearD, nearD);
                            Array.Copy(u.thumb, 0, nearThumb, nearCount * nearT, nearT);
                            nearOpq[nearCount] = u.opq;
                            nearPart[nearCount] = u.part;
                        }

                        fixed (float* pd = self.mean, pt = self.thumb, pms = nearMean, pts = nearThumb)
                        fixed (int* po = nearOpq, pp = nearPart, ph = nearHits, pmap = nearMap)
                        fixed (double* pa = nearArea)
                        {
                            var c = new DiceBurst.NearCtx
                            {
                                mean = pd, means = pms, thumb = pt, thumbs = pts, opq = po, part = pp, hits = ph, map = pmap, cellArea = pa, count = uniqDesc.Count, K = KK, cells = NT * NT,
                                selfOpq = self.opq, selfPart = self.part, area = E * E, tol2 = (double)tol * tol, useBias = biasR == 0 ? 1 : 0, bias = biasLimit,
                            };
                            DiceBurst.NearF.Invoke(&c, 0);
                            return c.n;
                        }
                    }

                    var excAt = new Dictionary<(int, int), int>();
                    var uniq = new List<(int x0, int y0)>();
                    var uniqAt = new Dictionary<(int, int), int>();
                    var placed = new Dictionary<(int, int), (int ci, int t)>(); // ブロックの位置 → 元 (アトラスに入るものは自分、向き 0)
                    // 縮小記録するなら、一番強い縮小でも許容誤差に収まるブロック (ベタ塗りなど) は縮小に任せる
                    // (共有すると四角形がブロックの数だけ要るが、縮小なら帯をまたいで 1 つにまとまる)。共有の元にもしない
                    int minTex = Texels(B, ShrinkDensities[0], fb);
                    var shrinkableCache = new Dictionary<(int, int, int, int), bool>();
                    bool ShrinkableAt(int x, int y, int tx, int ty)
                    {
                        if (x < 0 || y < 0 || x + B > w || y + B > h) return false;
                        lock (shrinkableCache)
                            if (shrinkableCache.TryGetValue((x, y, tx, ty), out bool hit)) return hit;
                        bool r = (tx >= B || SmoothX(x, y, B, B)) && (ty >= B || SmoothY(x, y, B, B)) &&
                                 CrossFitMax(spm, w, h, x, y, x, y, B, B, tx, ty, 0, p.shrinkDeltaE) <= p.shrinkDeltaE;
                        lock (shrinkableCache) shrinkableCache[(x, y, tx, ty)] = r;
                        return r;
                    }

                    // 面積半分以下に縮められるか (縦横どちらか、または両方を半分に)
                    bool HalfShrinkable(int x, int y, int halfTex) =>
                        ShrinkableAt(x, y, halfTex, B) || ShrinkableAt(x, y, B, halfTex);

                    // 共有せずに縮小に任せるブロック:
                    // ・一番強い縮小でも許容誤差に収まる (ベタ塗りなど)
                    // ・面積半分以下に縮められて、線対称の相手 (左右・上下) も同じく縮められる: 両方縮めても共有 (元の 1 つ分) より大きくならず、
                    //   縮小した区間どうしでまた共有できればさらに小さい
                    bool LeaveToShrink(int x, int y)
                    {
                        if (p.shrinkTolerance < 0 || minTex >= B) return false;
                        if (ShrinkableAt(x, y, minTex, minTex)) return true;
                        int halfTex = Texels(B, 0.5, fb);
                        if (halfTex >= B || !HalfShrinkable(x, y, halfTex)) return false;
                        bool any = false;
                        if (p.mirrorX >= 0)
                        {
                            int px = p.mirrorX - x - B + 1;
                            if (px != x)
                            {
                                any = true;
                                if (!HalfShrinkable(px, y, halfTex)) return false;
                            }
                        }

                        if (p.mirrorY >= 0)
                        {
                            int py = p.mirrorY - y - B + 1;
                            if (py != y)
                            {
                                any = true;
                                if (!HalfShrinkable(x, py, halfTex)) return false;
                            }
                        }

                        return any;
                    }
                    // ---- 差のマップによる線対称の共有 (線対称の許容度。線対称に合わせた並びのとき。左右・上下)
                    // 絵を反転して元と重ね、差の絶対値 (一番大きいチャンネル。透明な画素の色はまわりの色で埋めて比べる) をぼかして 2 値化すると、
                    // 反対側と本当に違う所 (模様・ボタン・非対称な飾りなど) だけが白く残る。白い所にかからないブロックは、反対側を反転して
                    // 共有しても自然に見える (細かなノイズ・わずかな陰影の違いは、ぼかしで消える)。色違いは全部で見る (どれかで白なら白)。
                    // 左右は、共有元を横に 1 画素ずらした重ね方も試す (対称線が所々 1 画素ずれている絵のため)
                    var regionX = new Dictionary<(int x, int y), int>(); // ブロックの位置 → 白い所にかからないずらし方の印 (ビット 0/1/2 = −1/0/+1 画素)
                    var regionY = new Dictionary<(int x, int y), int>();
                    if (p.mirrorStrict && p.mirrorDiffTolerance > 0)
                    {
                        if (WideMirror && p.mirrorX >= 0 && p.mirrorY < 0) WideMirrorShares();
                        if (p.mirrorX >= 0) regionX = RegionMirrorShares(false);
                        if (p.mirrorY >= 0) regionY = RegionMirrorShares(true);
                    }

                    // 輪郭・模様の所 (どれかの色違いで、まわりとの差が NaturalLineContrast を超える)
                    bool LineAt(int q)
                    {
                        for (int k = 0; k < KK; k++)
                            if (con[k][q] > NaturalLineContrast) return true;
                        return false;
                    }

                    // 反転して重ねた差のマップ (横にずらす画素の数 shifts ごと)
                    (bool[][] white, float[][] visM, float[][] rawM) MirrorMaps(bool vertical, int[] shifts)
                    {
                        int A = vertical ? p.mirrorY : p.mirrorX;
                        float thr = p.mirrorDiffTolerance;
                        // ずらし方ごとの「白い」画素 (全色違いの最大)
                        var white = new bool[shifts.Length][];
                        var visM = new float[shifts.Length][]; // 反転して重ねた差の目立ち度 (全色違いの最大)
                        var rawM = new float[shifts.Length][]; // 同じく、割り引かない色の差 ΔE (つなぎ目の判定用)
                        for (int si = 0; si < shifts.Length; si++)
                        {
                            int ox = shifts[si];
                            // 並列に作る候補どうしで同じマップを何度も作らないよう、作り終わるまで待たせる
                            if (p.cache != null) System.Threading.Monitor.Enter(p.cache.white);
                            try
                            {
                            if (p.cache != null && p.cache.white.TryGetValue((vertical, A, ox), out var cached) &&
                                p.cache.mirrorVis.TryGetValue((vertical, A, ox), out var cachedVis) &&
                                p.cache.mirrorRaw.TryGetValue((vertical, A, ox), out var cachedRaw))
                            {
                                white[si] = cached;
                                visM[si] = cachedVis;
                                rawM[si] = cachedRaw;
                                continue;
                            }

                            // 反転して重ねた差の目立ち度 (全色違いの最大)
                            float[] mx = BurstOps.Rent(w * h), mr = BurstOps.Rent(w * h);
                            Array.Clear(mx, 0, mx.Length);
                            Array.Clear(mr, 0, mr.Length);
                            var mf = new float[w * h];
                            for (int k = 0; k < KK; k++) MirrorVis(lab[k], con[k], w, h, vertical, A, ox, mx, mr, mf);

                            // 白い所 = 違う塊の全体: 目立ち度が許容度を超える画素を種に、許容度の半分以上の画素をつながる限り広げ
                            // (塊の縁・細い先までの全体)、さらに 1 画素広げる。塊が 1 画素でもかかるブロックは共有しない
                            var wh = white[si] = BlobExtent(mx, mx, w, h, thr, thr * 0.5f, mf);
                            visM[si] = mx;
                            rawM[si] = mr;
                            if (p.cache != null)
                            {
                                p.cache.white[(vertical, A, ox)] = wh;
                                p.cache.mirrorVis[(vertical, A, ox)] = mx;
                                p.cache.mirrorRaw[(vertical, A, ox)] = mr;
                            }
                            }
                            finally
                            {
                                if (p.cache != null) System.Threading.Monitor.Exit(p.cache.white);
                            }
                        }

                        return (white, visM, rawM);
                    }

                    // 辺からの距離で決まる重みを掛ける前の、つなぎ目の目立ち度の上限
                    float RegionSeamLimit() => Math.Max(0f, RegionSeamBase == 0 ? p.shareDeltaE : RegionSeamBase == 1 ? p.mirrorDiffTolerance : (p.shareDeltaE + p.mirrorDiffTolerance) * 0.5f);

                    // ---- 左右の線対称: 帯の区間のうち、反対側と違う塊にかからない範囲を、幅を決めずにまるごと反転して指す。
                    // ブロックの境目に縛られないので、細い房・区間の端まで共有でき、四角形も増えない (区間全体が共有なら 0、片側なら 1、途中なら 2 つ増える)。
                    // 縮小に任せる所・色違いごとに絵が違う所・ブロックの指定がある所は、ブロックごとの共有に任せる
                    void WideMirrorShares()
                    {
                        int A = p.mirrorX;
                        var (white, visM, rawM) = MirrorMaps(false, new[] { 0 });
                        var (wh, vis, raw) = (white[0], visM[0], rawM[0]);
                        float lim = RegionSeamLimit() * wTab[E + E / 2]; // 辺の中央の重み
                        bool Edited(int x, int y, int ww) => p.edits != null && p.edits.Any(e => e != null && e.kind != SVCEditKind.Magnify &&
                            (e.Hits(x, y, ww, B) || (e.kind == SVCEditKind.ShareDest && e.sx >= x && e.sx < x + ww && e.sy >= y && e.sy < y + B)));
                        MirrorSides(A, out _, out int highStart);
                        var rest = new List<(int x0, int y0, int w, int h)>();
                        foreach (var sp in spans)
                        {
                            int from = Math.Max(sp.x0, highStart), end = Math.Min(sp.x0 + sp.w, w);
                            if (sp.h != B || sp.y0 < 0 || sp.y0 + B > h || from >= end || (p.mirrorAreaH > 0 && sp.y0 + B > p.mirrorAreaH))
                            {
                                rest.Add(sp);
                                continue;
                            }

                            var bad = new bool[end - from];
                            void Mark(int a, int b)
                            {
                                for (int x = Math.Max(a, from); x < Math.Min(b, end); x++) bad[x - from] = true;
                            }

                            for (int x = from; x < end; x++)
                            {
                                int sx = A - x;
                                bool b = sx < 0 || !spans.Any(s => s.y0 == sp.y0 && s.h == B && sx >= s.x0 && sx < s.x0 + s.w);
                                for (int y = Math.Max(0, sp.y0 - 1); y < Math.Min(h, sp.y0 + B + 1) && !b; y++) b = wh[y * w + x];
                                for (int y = sp.y0; y < sp.y0 + B && !b; y++)
                                {
                                    int q = y * w + x;
                                    b = p.shareByLines ? (y == sp.y0 || y == sp.y0 + B - 1) && raw[q] > lim && LineAt(q) : vis[q] > lim || raw[q] > lim;
                                }

                                if (b) Mark(x - 1, x + 2);
                            }

                            for (int bx = highStart + Mod(A + 1 - gx - highStart, B) - B; bx < end; bx += B)
                            {
                                int px = A - bx - B + 1;
                                if (bx + B <= from) continue;
                                bool full = bx >= from && bx + B <= end;
                                if ((full && (LeaveToShrink(bx, sp.y0) || LeaveToShrink(px, sp.y0))) || DestAlt(bx, sp.y0) != 0 || DestAlt(px, sp.y0) != 0 ||
                                    Edited(bx, sp.y0, B) || Edited(px, sp.y0, B)) Mark(bx, bx + B);
                            }

                            // つなぎ目 (範囲の左右の端) で線が途切れるなら、途切れない所まで縮める
                            bool Broken(int x)
                            {
                                for (int y = sp.y0; y < sp.y0 + B; y++)
                                    if (raw[y * w + x] > lim && LineAt(y * w + x)) return true;
                                return false;
                            }

                            int left = sp.x0; // まだ決まっていない残りの左端
                            for (int a = from; a < end;)
                            {
                                if (bad[a - from])
                                {
                                    a++;
                                    continue;
                                }

                                int z = a;
                                while (z < end && !bad[z - from]) z++;
                                int next = z;
                                while (a < z && a > sp.x0 && Broken(a)) a++;
                                while (z > a && z < sp.x0 + sp.w && Broken(z - 1)) z--;
                                int full = sp.x0 + sp.w;
                                double Rest(int l, int r) => r > l ? CostOf(r - l, B) : 0;
                                // 右側の残りはこのあとさらに共有できるかもしれないが、そのままアトラスに入るものとして比べる
                                if (z > a && Rest(left, full) > Rest(left, a) + Rest(z, full) + SpriteQuadBytes)
                                {
                                    if (a > left) rest.Add((left, sp.y0, a - left, B));
                                    wide.Add((a, sp.y0, z - a, B, A - z + 1));
                                    // 元の範囲は、縮小・色違いごとのブロックで分けない
                                    for (int g = A - z + 1 - Mod(A - z + 1 - gx, B); g < A - a + 1; g += B) guard.Add((sp.y0, g));
                                    left = z;
                                }

                                a = next;
                            }

                            if (left < sp.x0 + sp.w) rest.Add((left, sp.y0, sp.x0 + sp.w - left, sp.h));
                        }

                        spans = rest;
                    }

                    Dictionary<(int x, int y), int> RegionMirrorShares(bool vertical)
                    {
                        var res = new Dictionary<(int x, int y), int>();
                        int A = vertical ? p.mirrorY : p.mirrorX;
                        int half = (A + 1) / 2;
                        var shifts = p.shiftShare && !vertical ? new[] { 0, -1, 1 } : new[] { 0 };
                        var (white, visM, rawM) = MirrorMaps(vertical, shifts);
                        foreach (var sp in spans)
                        {
                            if (sp.h != B || (p.mirrorAreaH > 0 && sp.y0 + sp.h > p.mirrorAreaH)) continue;
                            foreach (int bx in BlockXs(sp.x0, sp.w, B, gx, p.mirrorX))
                            {
                                int px = bx, py = sp.y0;
                                if (vertical)
                                {
                                    if (sp.y0 < half) continue; // 共有先になる側だけ
                                    py = A - sp.y0 - B + 1;
                                    if (py < 0 || py + B > h) continue;
                                }
                                else
                                {
                                    if (bx < half) continue;
                                    px = A - bx - B + 1;
                                    if (px < 0 || px + B > w) continue;
                                }

                                if (LeaveToShrink(bx, sp.y0) || LeaveToShrink(px, py)) continue;
                                int okMask = 0;
                                for (int si = 0; si < shifts.Length; si++)
                                {
                                    // ブロックと周り 1px に白い所がない
                                    bool okB = true;
                                    for (int y = Math.Max(0, sp.y0 - 1); y < Math.Min(h, sp.y0 + B + 1) && okB; y++)
                                        for (int x = Math.Max(0, bx - 1); x < Math.Min(w, bx + B + 1); x++)
                                            if (white[si][y * w + x])
                                            {
                                                okB = false;
                                                break;
                                            }

                                    // つなぎ目: ブロックの中の画素の目立ち度が、辺からの距離で決まる上限以下 (共有の許容誤差 × 重み。
                                    // 辺は 0.8 倍で厳しく、中心ほど緩く。塊にかからなくても、つなぎ目の目立つ段差は作らない)
                                    float seamLim = RegionSeamLimit();
                                    for (int jj = 0; jj < B && okB && RegionSeamCheck; jj++)
                                    {
                                        int y = sp.y0 + jj;
                                        if (y < 0 || y >= h) continue;
                                        for (int ii = 0; ii < B; ii++)
                                        {
                                            int x = bx + ii;
                                            if (x < 0 || x >= w) continue;
                                            int qw = (jj + 1) * E + ii + 1;
                                            float lim = seamLim * wTab[qw];
                                            // 辺 (つなぎ目) は割り引かない色の差、それ以外は目立ち度で
                                            bool bad = natural
                                                // 自然な見た目: 違う塊は白い所で避けているので、つなぎ目で線・輪郭が途切れる所だけ
                                                ? edgeTab[qw] && rawM[si][y * w + x] > lim && LineAt(y * w + x)
                                                : visM[si][y * w + x] > lim || (EdgeRawCheck && edgeTab[qw] && rawM[si][y * w + x] > lim);
                                            if (bad)
                                            {
                                                okB = false;
                                                break;
                                            }
                                        }
                                    }

                                    if (okB) okMask |= 1 << (shifts[si] + 1);
                                }

                                if (okMask != 0) res[(bx, sp.y0)] = okMask;

                                ShareDiag?.AppendLine($"    region{(vertical ? "Y" : "X")} {bx},{sp.y0} cand {res.ContainsKey((bx, sp.y0))}");
                            }
                        }

                        return res;
                    }

                    foreach (var sp in spans)
                    {
                        if (sp.h != B) continue;
                        // 区間ごとに: 共有の候補を探す → 得な共有だけ残す。得にならなかったブロックはアトラスに入るので、
                        // 共有の元にできる。そうして探し直すと、続いた共有 (1 つの四角形) になりやすい (数回まで)
                        var forced = new HashSet<int>();
                        var spanPromoted = new List<(int, int)>(); // 縮小に任せたが元にしたブロック (この区間の探し直しで戻す)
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
                            nearCount = Math.Min(nearCount, u0);
                        }

                        foreach (var key in placed.Keys.Where(k => k.Item2 == sp.y0 && k.Item1 >= sp.x0 && k.Item1 < sp.x0 + sp.w).Concat(spanPromoted).ToList())
                        {
                            placed.Remove(key);
                            uniqAt.Remove(key);
                        }

                        spanPromoted.Clear();

                        blocks = new List<(int x, int src, int t)>(); // src = -1: アトラスに入る (元になれる)、-2: 縮小に任せる
                        foreach (int bx in BlockXs(sp.x0, sp.w, B, gx, p.mirrorX))
                        {
                            if (LeaveToShrink(bx, sp.y0))
                            {
                                if (ShareDiag != null && p.mirrorStrict && iter == 0) ShareDiag.AppendLine($"    blk {bx},{sp.y0} shrink");
                                blocks.Add((bx, -2, 0)); // 共有しない・元にもしない
                                continue;
                            }

                            var desc = Describe(bx, sp.y0);
                            List<(int i, int j)> order = null;
                            int found = -1, ft = 0, fexc = 0;
                            bool force = forced.Contains(bx); // アトラスに入れる (共有しない)
                            if (p.mirrorStrict && (p.mirrorX >= 0 || p.mirrorY >= 0) &&
                                (p.mirrorX < 0 || bx + B <= (p.mirrorX + 1) / 2) && (p.mirrorY < 0 || sp.y0 + B <= (p.mirrorY + 1) / 2))
                                force = true; // 最初の象限
                            // 1 つ前の続き
                            if (!force && blocks.Count > 0 && blocks[blocks.Count - 1].src >= 0 && blocks[blocks.Count - 1].x == bx - B && (blocks[blocks.Count - 1].t & 1) == 0)
                            {
                                var pv = blocks[blocks.Count - 1];
                                var u = uniq[pv.src];
                                int nx = u.x0 + ((pv.t & 7) == 0 || (pv.t & 7) == 6 ? B : -B);
                                int sh = ShiftOf(pv.t);
                                if (uniqAt.TryGetValue((nx, u.y0), out int ci) && (sh == 0 || uniqAt.ContainsKey((nx + sh * B, u.y0))))
                                {
                                    if (CloseE(bx, sp.y0, order, nx + sh, u.y0, pv.t & 7, out int ex0))
                                    {
                                        found = ci;
                                        ft = pv.t & ~RegionShare;
                                        fexc = ex0;
                                    }
                                }
                            }

                            // 対称線に合わせた並びなら、対称な位置のブロック (左右反転・上下反転・180° 回転) を先に試す
                            if (!force && found < 0 && (p.mirrorX >= 0 || p.mirrorY >= 0))
                            {
                                var partners = new List<(int x, int y, int t)>();
                                var promotedNow = new List<(int x, int y)>();
                                // 画素 i の相手は A − i なので、ブロック [b, b + B) の相手は [A − b − B + 1, A − b + 1)
                                int mx = p.mirrorX >= 0 ? p.mirrorX - bx - B + 1 : int.MinValue, my = p.mirrorY >= 0 ? p.mirrorY - sp.y0 - B + 1 : int.MinValue;
                                if (p.mirrorX >= 0) partners.Add((mx, sp.y0, 4));
                                if (p.mirrorY >= 0) partners.Add((bx, my, 6));
                                if (p.mirrorX >= 0 && p.mirrorY >= 0) partners.Add((mx, my, 2));
                                foreach (var (px, py, pt) in partners)
                                {
                                    // 対称な位置のブロックが縮小に任せたブロックでも、こちらが色違いごとのブロックを持つ (共通のブロックは縮小できない) なら、
                                    // 対称な位置のブロックを元にしてみる (共有できたら元は縮小しない。縮小で減る分より、共通のブロックが減る分が大きい)
                                    if (!placed.ContainsKey((px, py)) && DestAlt(bx, sp.y0) != 0 && LeaveToShrink(px, py) &&
                                        spans.Any(s2 => s2.h == B && s2.y0 == py && px >= s2.x0 && px + B <= s2.x0 + s2.w))
                                    {
                                        placed[(px, py)] = (uniq.Count, 0);
                                        uniqAt[(px, py)] = uniq.Count;
                                        uniq.Add((px, py));
                                        uniqDesc.Add(Describe(px, py));
                                        promotedNow.Add((px, py));
                                    }

                                    // 対称な位置のブロックが共有なら、その元を向きを重ねて指す
                                    if (!placed.TryGetValue((px, py), out var pl) || (pl.t & ShiftMask) != 0) continue;
                                    // 縮小に任せたブロックを元にするのは、色違いを除いた共有だけ (全部の色違いで合うなら、こちらも縮小に任せられる所)
                                    bool viaPromoted = promotedNow.Contains((px, py));
                                    int tc = Compose(pt, pl.t & 7);
                                    var u = uniq[pl.ci];
                                    if (ShareDiag != null && p.mirrorStrict && pt == 4)
                                    {
                                        var dg = new double[9];
                                        closeSkip = DestAlt(bx, sp.y0);
                                        Close(bx, sp.y0, order, u.x0, u.y0, tc, dg);
                                        closeSkip = 0;
                                        ShareDiag.AppendLine($"    pair {bx},{sp.y0} <- {u.x0},{u.y0} t{tc} opq {desc.opq}: all {dg[0] * 100:F1} edge {dg[1] * 100:F1} bias {dg[2] * 100:F1} sub {dg[3] * 100:F1} diffColor {dg[4] * 100:F1} opposite {dg[5]} edgeRaw {dg[6]} vis {dg[7]} worst {dg[8]:F2} misal {Misaligned(bx, sp.y0, u.x0, u.y0, tc)}");
                                    }

                                    // 線対称の許容度 (差のマップ) の候補なら、ブロックごとの厳しい判定をせずに共有する。
                                    // 白い所にかからないずらし方のうち、画素の差が一番小さいものを使い、1 画素ずれて見えるなら使わない
                                    if (!viaPromoted && pl.t == 0 && ((pt == 4 && regionX.TryGetValue((bx, sp.y0), out int rmask)) || (pt == 6 && regionY.TryGetValue((bx, sp.y0), out rmask))))
                                    {
                                        // 左のブロックと同じずらし方を先に試す (同じなら 1 つの四角形にまとめられる)。
                                        // そのあとは差の小さい順。1 画素ずれて見えないものを使う
                                        var opts = new List<(int so, double e)>();
                                        for (int so = -1; so <= 1; so++)
                                        {
                                            if ((rmask & (1 << (so + 1))) == 0 || (so != 0 && !uniqAt.ContainsKey((u.x0 + so * B, u.y0)))) continue;
                                            opts.Add((so, RawSse(bx, sp.y0, u.x0 + so, u.y0, tc, 0, 0)));
                                        }

                                        int prevShift = blocks.Count > 0 && blocks[blocks.Count - 1].src >= 0 && blocks[blocks.Count - 1].x == bx - B &&
                                                        (blocks[blocks.Count - 1].t & 7) == tc ? ShiftOf(blocks[blocks.Count - 1].t) : int.MinValue;
                                        int rox = int.MinValue;
                                        foreach (var o in opts.OrderBy(o => o.so == prevShift ? 0 : 1).ThenBy(o => o.e))
                                            if (!Misaligned(bx, sp.y0, u.x0 + o.so, u.y0, tc))
                                            {
                                                rox = o.so;
                                                break;
                                            }

                                        if (rox != int.MinValue)
                                        {
                                            found = pl.ci;
                                            ft = tc | RegionShare | (rox < 0 ? ShiftLeft : rox > 0 ? ShiftRight : 0);
                                            break;
                                        }
                                    }

                                    if (!CloseE(bx, sp.y0, order, u.x0, u.y0, tc, out int ex1))
                                    {
                                        // 共有元を横に 1 画素ずらして試す (手描きの左右で対称線が所々 1 画素ずれている所)。
                                        // ずらした分の列は、となりのアトラスに入るブロックにあること (区間の中なので、のりしろも本物の画素)
                                        int shifted = 0;
                                        if (p.shiftShare && (tc & 1) == 0 && !viaPromoted)
                                            foreach (int ox in new[] { -1, 1 })
                                                if (uniqAt.ContainsKey((u.x0 + ox * B, u.y0)) && CloseE(bx, sp.y0, order, u.x0 + ox, u.y0, tc, out int ex2))
                                                {
                                                    shifted = ox;
                                                    fexc = ex2;
                                                    break;
                                                }

                                        if (shifted != 0)
                                        {
                                            found = pl.ci;
                                            ft = tc | (shifted < 0 ? ShiftLeft : ShiftRight);
                                            break;
                                        }

                                        continue;
                                    }

                                    if (viaPromoted && ex1 == 0) continue;
                                    found = pl.ci;
                                    ft = tc;
                                    fexc = ex1;
                                    break;
                                }

                                // 元にしなかった縮小に任せたブロックは戻す (後から足したものから)
                                for (int q = promotedNow.Count - 1; q >= 0; q--)
                                {
                                    var key = promotedNow[q];
                                    int ci = uniqAt[key];
                                    if (ci == found && found >= 0)
                                    {
                                        spanPromoted.Add(key);
                                        continue;
                                    }

                                    if (ci != uniq.Count - 1) continue;
                                    uniq.RemoveAt(ci);
                                    uniqDesc.RemoveAt(ci);
                                    nearCount = Math.Min(nearCount, ci);
                                    uniqAt.Remove(key);
                                    placed.Remove(key);
                                }
                            }

                            if (!force && found < 0)
                            {
                                var cands = new List<(int ci, int t, double ring)>();
                                // 平均の差・縮小した絵の差 (向きごと) が上限以下のものだけ残す
                                int nHit = NearBlocks(desc);
                                for (int i = 0; i < nHit; i++)
                                {
                                    int ci = nearHits[i] >> 3, t = nearHits[i] & 7;
                                    cands.Add((ci, t, Ring(bx, sp.y0, uniq[ci].x0, uniq[ci].y0, t)));
                                }

                                foreach (var c in cands.OrderBy(c => c.ring))
                                {
                                    if (!CloseE(bx, sp.y0, order, uniq[c.ci].x0, uniq[c.ci].y0, c.t, out int ex3)) continue;
                                    found = c.ci;
                                    ft = c.t;
                                    fexc = ex3;
                                    break;
                                }
                            }

                            if (ShareDiag != null && p.mirrorStrict && iter == 0)
                                ShareDiag.AppendLine($"    blk {bx},{sp.y0} {(found >= 0 ? "share" : force ? "forced" : "atlas")} opq {desc.opq} alt {DestAlt(bx, sp.y0)} exc {fexc}");
                            if (found >= 0)
                            {
                                blocks.Add((bx, found, ft));
                                placed[(bx, sp.y0)] = (found, ft);
                                excAt[(bx, sp.y0)] = fexc;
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
                            // 線対称の許容度で共有した印は、まとめるかどうかに関係しない (向き・ずらし方が同じならまとめる)
                            if (runs.Count > 0 && i > 0 && blocks[i - 1].src >= 0 && blocks[i - 1].x == b.x - B && ((blocks[i - 1].t ^ b.t) & ~RegionShare) == 0 && (b.t & 1) == 0 &&
                                excAt.GetValueOrDefault((b.x - B, sp.y0)) == excAt.GetValueOrDefault((b.x, sp.y0)))
                            {
                                var a = uniq[blocks[i - 1].src];
                                var c = uniq[b.src];
                                cont = c.y0 == a.y0 && c.x0 == a.x0 + ((b.t & 7) == 0 || (b.t & 7) == 6 ? B : -B) && runs[runs.Count - 1].x0 + runs[runs.Count - 1].m * B == b.x;
                            }

                            if (cont)
                            {
                                runs[runs.Count - 1] = (runs[runs.Count - 1].x0, runs[runs.Count - 1].m + 1);
                                runSrc[runSrc.Count - 1] = (runSrc[runSrc.Count - 1].first, b.src, runSrc[runSrc.Count - 1].t | b.t);
                            }
                            else
                            {
                                runs.Add((b.x, 1));
                                runSrc.Add((b.src, b.src, b.t));
                            }
                        }

                        ok = new bool[runs.Count];
                        var flats = blocks.Where(q => q.src == -2).Select(q => (q.x, q.x + B)).ToList();
                        // 色違いを除いた共有は、どのみち色違いごとのブロックで区間が分かれる所なので、四角形は増えずに共通のブロックが減る。
                        // 必ず共有にし、となりの列の得もそれを前提に測る (共有の列が続けば、区間を分けずに済む)
                        var forcedRuns = runs.Select(rn => excAt.GetValueOrDefault((rn.x0, sp.y0)) != 0).ToArray();
                        AcceptRuns(runs, sp.x0, sp.w, B, cell, bytesPx, ok, flats, forcedRuns);
                        for (int r = 0; r < runs.Count; r++)
                            if (forcedRuns[r]) ok[r] = true;
                        if (ShareDiag != null && p.mirrorStrict)
                            ShareDiag.AppendLine($"    runs {sp.y0} it{iter} span {sp.x0}+{sp.w}: " + string.Join(" ", Enumerable.Range(0, runs.Count).Select(r => $"{runs[r].x0}x{runs[r].m}/{runSrc[r].t & 0xFFFF:X}{(ok[r] ? "" : "!")}")));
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
                            var o = (t & 7) == 0 || (t & 7) == 6 || (t & 1) != 0 ? uniq[first] : uniq[last];
                            int shx = ShiftOf(t);
                            if (shx != 0) shiftedShares += runs[r].m;
                            shares.Add((runs[r].x0, sp.y0, runs[r].m, o.x0 + shx, o.y0, t & ~ShiftMask, excAt.GetValueOrDefault((runs[r].x0, sp.y0))));
                            for (int k = 0; k < runs[r].m; k++)
                            {
                                isDup.Add((runs[r].x0 + k * B, sp.y0));
                                // ずらしたときは、ずらした範囲を元として守る (となりのブロックの 1 列も同じ区間・同じ倍率にする)
                                guard.Add((o.y0, o.x0 + shx + k * B));
                            }
                        }
                    }

                    // 最初の側 (線対称の元の側) で色違いごとのブロックを持つブロックは、対称な位置のブロックがアトラスに入っていれば、
                    // 絵が違う色違いを除いて、それを反転して共有する (共通のブロックが減る。除いた色違いは専用のブロックを置く)。
                    // ほかの共有の元になっているブロックは変えない
                    if (p.mirrorX >= 0 || p.mirrorY >= 0)
                    {
                        var firstSide = uniq.Where(u => !isDup.Contains(u) && DestAlt(u.x0, u.y0) != 0).OrderBy(u => u.y0).ThenBy(u => u.x0).ToList();
                        foreach (var (bx, by) in firstSide)
                        {
                            if (guard.Any(g => g.y0 == by && g.x0 < bx + B && g.x0 + B > bx)) continue;
                            var partners = new List<(int x, int y, int t)>();
                            if (p.mirrorX >= 0) partners.Add((p.mirrorX - bx - B + 1, by, 4));
                            if (p.mirrorY >= 0) partners.Add((bx, p.mirrorY - by - B + 1, 6));
                            foreach (var (px, py, pt) in partners)
                            {
                                if ((px, py) == (bx, by) || !uniqAt.ContainsKey((px, py)) || isDup.Contains((px, py))) continue;
                                if (!CloseE(bx, by, null, px, py, pt, out int ex) || ex == 0) continue;
                                // となりの共有に続けられるなら 1 つの列にする (反転の向きでは元は左へ続く)
                                int last = shares.Count - 1;
                                if (last >= 0 && shares[last].y0 == by && shares[last].x0 + shares[last].m * B == bx && shares[last].t == pt &&
                                    shares[last].exc == ex && shares[last].sy == py && (pt == 4 ? shares[last].sx == px + B : shares[last].sx + shares[last].m * B == px))
                                {
                                    var sl = shares[last];
                                    shares[last] = (sl.x0, sl.y0, sl.m + 1, pt == 4 ? px : sl.sx, sl.sy, sl.t, sl.exc);
                                }
                                else shares.Add((bx, by, 1, px, py, pt, ex));
                                isDup.Add((bx, by));
                                guard.Add((py, px));
                                ShareDiag?.AppendLine($"    firstside {bx},{by} <- {px},{py} t {pt} exc {ex}");
                                break;
                            }
                        }
                    }
                }

                // ---- ブロックの指定の共有 (エージェント用 API)。自動の共有のあとに直す
                if (p.edits != null && p.edits.Any(e => e != null && (e.kind == SVCEditKind.ShareSource || e.kind == SVCEditKind.ShareDest || e.kind == SVCEditKind.MirrorShare ||
                                                                     ((e.kind == SVCEditKind.VariantOwn || e.kind == SVCEditKind.Shrink) && e.on))))
                    ApplyShareEdits();

                void ApplyShareEdits()
                {
                    // ブロックの一覧 (高さ B の帯の区間にある、境目の格子のブロック。線対称なら向こう側は反転した格子)
                    var blocks = new List<(int x, int y)>();
                    foreach (var sp in spans)
                        if (sp.h == B)
                            foreach (int bx in BlockXs(sp.x0, sp.w, B, gx, p.mirrorX))
                                if (bx >= 0 && bx + B <= w) blocks.Add((bx, sp.y0));
                    var blockSet = new HashSet<(int, int)>(blocks);
                    (int x, int y)? BlockAt(int px, int py)
                    {
                        foreach (var b in blocks)
                            if (px >= b.x && px < b.x + B && py >= b.y && py < b.y + B) return b;
                        return null;
                    }

                    IEnumerable<(int x, int y)> BlocksIn(SVCBlockEdit e) => blocks.Where(b => e.Hits(b.x, b.y, B, B));

                    // 手動の共有 (共有先 → 元, 向き)
                    var manual = new Dictionary<(int x, int y), ((int x, int y) src, int t)>();
                    var noDest = new HashSet<(int, int)>();    // 共有先にしない
                    var noSource = new HashSet<(int, int)>();  // 共有の元にしない
                    var mustAtlas = new HashSet<(int, int)>(); // 共有の元にする (アトラスに入れる)
                    var noMirror = new HashSet<(int, int)>();  // 線対称の反転共有をしない
                    // 向き (0〜7。90° 回転は正方形のブロックなので全部使える) のうち、元を置いたときの差が一番小さいもの
                    int BestT((int x, int y) src, (int x, int y) dst)
                    {
                        int bt = 0;
                        double be = double.MaxValue;
                        for (int t = 0; t < 8; t++)
                        {
                            double e = 0;
                            foreach (var f in pm)
                                for (int j = 0; j < B && e < be; j++)
                                    for (int i = 0; i < B; i++)
                                    {
                                        Xf(t, B, B, i, j, out int si, out int sj);
                                        int q = ((dst.y + j) * w + dst.x + i) * 4, qs = ((src.y + sj) * w + src.x + si) * 4;
                                        for (int c = 0; c < 4; c++)
                                        {
                                            double d = f[q + c] - f[qs + c];
                                            e += d * d;
                                        }
                                    }

                            if (e < be)
                            {
                                be = e;
                                bt = t;
                            }
                        }

                        return bt;
                    }

                    foreach (var e in p.edits)
                    {
                        if (e == null) continue;
                        switch (e.kind)
                        {
                            case SVCEditKind.VariantOwn:
                                // 色違い特有にするブロックは共有の元にしない (共有先がその色違いの元を失うため)
                                if (e.on)
                                    foreach (var b in BlocksIn(e))
                                        noSource.Add(b);
                                break;
                            case SVCEditKind.Shrink:
                                // 縮小を指定したブロックは共有に使わない (共有の元・先は縮小できないため、指定を優先する)
                                if (e.on)
                                    foreach (var b in BlocksIn(e))
                                    {
                                        noSource.Add(b);
                                        noDest.Add(b);
                                    }

                                break;
                            case SVCEditKind.ShareSource:
                                foreach (var b in BlocksIn(e))
                                {
                                    if (e.on)
                                    {
                                        mustAtlas.Add(b);
                                        noSource.Remove(b);
                                    }
                                    else
                                    {
                                        noSource.Add(b);
                                        mustAtlas.Remove(b);
                                    }
                                }

                                break;
                            case SVCEditKind.ShareDest:
                                if (!e.on)
                                {
                                    foreach (var b in BlocksIn(e))
                                    {
                                        noDest.Add(b);
                                        manual.Remove(b);
                                    }

                                    break;
                                }

                                {
                                    var d = BlockAt(e.x + e.w / 2, e.y + e.h / 2);
                                    var sb = BlockAt(e.sx, e.sy);
                                    if (d == null || sb == null || d.Value == sb.Value) break;
                                    manual[d.Value] = (sb.Value, BestT(sb.Value, d.Value));
                                    noDest.Remove(d.Value);
                                }

                                break;
                            case SVCEditKind.MirrorShare:
                                foreach (var b in BlocksIn(e))
                                {
                                    // 元 = 最初の側 (対称線の手前) のブロック。相手 = 左右・上下・両方の対称な位置
                                    int sx0 = b.x, sy0 = b.y;
                                    if (p.mirrorX >= 0 && b.x * 2 + B - 1 > p.mirrorX) sx0 = p.mirrorX - b.x - B + 1;
                                    if (p.mirrorY >= 0 && b.y * 2 + B - 1 > p.mirrorY) sy0 = p.mirrorY - b.y - B + 1;
                                    var src = (sx0, sy0);
                                    if (!blockSet.Contains(src)) continue;
                                    var partners = new List<((int, int) pos, int t)>();
                                    if (p.mirrorX >= 0) partners.Add(((p.mirrorX - sx0 - B + 1, sy0), 4));
                                    if (p.mirrorY >= 0) partners.Add(((sx0, p.mirrorY - sy0 - B + 1), 6));
                                    if (p.mirrorX >= 0 && p.mirrorY >= 0) partners.Add(((p.mirrorX - sx0 - B + 1, p.mirrorY - sy0 - B + 1), 2));
                                    foreach (var (pos, t) in partners)
                                    {
                                        if (pos == src || !blockSet.Contains(pos)) continue;
                                        if (e.on)
                                        {
                                            manual[pos] = (src, t);
                                            noDest.Remove(pos);
                                            noMirror.Remove(pos);
                                        }
                                        else
                                        {
                                            if (manual.TryGetValue(pos, out var m) && m.src == src) manual.Remove(pos);
                                            noMirror.Add(pos);
                                        }
                                    }

                                    if (!e.on) noMirror.Add(src);
                                }

                                break;
                        }
                    }

                    // 共有の元は、アトラスに入るブロックであること
                    foreach (var m in manual.Values) mustAtlas.Add(m.src);
                    // 自動の共有の列のうち、指定とぶつかるものはやめる (列ごと)
                    bool Conflicts((int x0, int y0, int m, int sx, int sy, int t, int exc) sh)
                    {
                        bool mirrorT = (sh.t & 7) == 4 || (sh.t & 7) == 6 || (sh.t & 7) == 2;
                        for (int k = 0; k < sh.m; k++)
                        {
                            var d = (sh.x0 + k * B, sh.y0);
                            if (noDest.Contains(d) || manual.ContainsKey(d) || mustAtlas.Contains(d)) return true;
                            if (mirrorT && noMirror.Contains(d)) return true;
                        }

                        var sr = new RectInt(sh.sx, sh.sy, sh.m * B, B);
                        foreach (var b in noSource)
                            if (sr.Overlaps(new RectInt(b.Item1, b.Item2, B, B))) return true;
                        if (mirrorT)
                            foreach (var b in noMirror)
                                if (sr.Overlaps(new RectInt(b.Item1, b.Item2, B, B))) return true;
                        return false;
                    }

                    for (int i = shares.Count - 1; i >= 0; i--)
                    {
                        if (!Conflicts(shares[i])) continue;
                        for (int k = 0; k < shares[i].m; k++) isDup.Remove((shares[i].x0 + k * B, shares[i].y0));
                        shares.RemoveAt(i);
                    }

                    // 手動の共有を足す (元が別の共有の共有先なら、元をアトラスに戻す)
                    foreach (var kv in manual)
                    {
                        var (dst, (src, t)) = (kv.Key, kv.Value);
                        if (manual.ContainsKey(src) || noDest.Contains(dst)) continue;
                        for (int i = shares.Count - 1; i >= 0; i--)
                        {
                            var sh = shares[i];
                            bool hit = false;
                            for (int k = 0; k < sh.m; k++)
                                if ((sh.x0 + k * B, sh.y0) == src || (sh.x0 + k * B, sh.y0) == dst) hit = true;
                            if (!hit) continue;
                            for (int k = 0; k < sh.m; k++) isDup.Remove((sh.x0 + k * B, sh.y0));
                            shares.RemoveAt(i);
                        }

                        shares.Add((dst.x, dst.y, 1, src.x, src.y, t, 0));
                        isDup.Add(dst);
                    }

                    // 共有の元の印を、残った共有から作り直す (やめた共有の元は、縮小・色違い特有にしてよい)
                    guard.Clear();
                    foreach (var sh in shares)
                        for (int k = 0; k < sh.m; k++)
                            guard.Add((sh.sy, sh.sx + k * B));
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

                // ---- 解像度を変えて記録 (描くときはバイリニアで引き伸ばす・縮める)。区間ごとのアトラスでの大きさ (テクセル) を tex に。
                // 単純な所 (単色・なめらかなグラデーション) は横・縦それぞれ、引き伸ばしても誤差 (全色違いの乗算済み RGBA の RMS) が
                // 許容誤差以内に収まる一番低い解像度に、複雑な所は描き戻した誤差で選んで高い解像度にする。大きさは 1 テクセル単位
                // (のりしろ込みで圧縮のブロックの倍数になるまでの空きは使う)。テクセルは、画素の中心が元に近くなる最小二乗で求める。
                // 区間を幅 chunkW ごとに調べ、となりと解像度をそろえて 1 つにすると得 (四角形・のりしろが減る) ならまとめる。
                // 共有の元のブロックは変えない
                var tex = new List<(int ax, int ay)>();
                bool ResizedP(int i) => tex[i].ax != pieces[i].w || tex[i].ay != pieces[i].h;
                double CostOf(int ax, int ay) => (double)CellSize(ax, fb) * CellSize(ay, fb) * bytesPx + SpriteQuadBytes;
                bool Guarded(int y0, int x, int cw)
                {
                    foreach (var g in guard)
                        if (g.y0 == y0 && g.x0 < x + cw && g.x0 + B > x)
                            return true;
                    return false;
                }

                int chunkW = (B + 3) / 4 * 4;
                List<(int x, int w)> Chunks(int x0, int wd)
                {
                    var res = new List<(int x, int w)>();
                    for (int x = x0; x < x0 + wd;)
                    {
                        int next = x + chunkW - Mod(x - gx, chunkW);
                        int cw2 = Math.Min(next, x0 + wd) - x;
                        res.Add((x, cw2));
                        x += cw2;
                    }

                    return res;
                }

                bool Fits(int x, int y, int cw, int ch, int ax, int ay)
                {
                    if (ax < cw && !SmoothX(x, y, cw, ch)) return false;
                    if (ay < ch && !SmoothY(x, y, cw, ch)) return false;
                    // 引き伸ばしたときに、どの画素もどのチャンネルも「許容色変化量」以上変わらない
                    if (p.cache == null) return CrossFitMax(spm, w, h, x, y, x, y, cw, ch, ax, ay, 0, p.shrinkDeltaE) <= p.shrinkDeltaE;
                    // 並べ方の候補によらず同じ結果
                    var key = (x, y, cw, ch, ax, ay);
                    if (p.cache.fits.TryGetValue(key, out bool hit)) return hit;
                    return p.cache.fits[key] = CrossFitMax(spm, w, h, x, y, x, y, cw, ch, ax, ay, 0, p.shrinkDeltaE) <= p.shrinkDeltaE;
                }

                // 縮小のテクセル数と解像度の候補 (小さい順、解像度 lb 以上)。最後はそのまま (n, 1)
                List<(int m, double d)> ShrinkCounts(int n, double lb, bool can)
                {
                    var res = new List<(int m, double d)>();
                    if (can)
                        foreach (double d in ShrinkDensities)
                        {
                            if (d < lb - 1e-9) continue;
                            int m = Texels(n, d, fb);
                            if (m < n && (res.Count == 0 || res[res.Count - 1].m < m)) res.Add((m, d));
                        }

                    res.Add((n, 1));
                    return res;
                }

                // 許容誤差に収まる一番小さい大きさと、その解像度 (候補の値。解像度は lbx, lby 以上)。誤差は解像度にほぼ単調なので、
                // 横・縦それぞれもう一方を縮めないときの境目を二分探索し、両方縮めて収まらなければ、大きさが増えにくい方を 1 段ずつ上げる
                (int ax, int ay, double dx, double dy) BestShrink(int x, int y, int cw, int ch, double lbx, double lby)
                {

                    var cx = ShrinkCounts(cw, lbx, SmoothX(x, y, cw, ch));
                    var cy = ShrinkCounts(ch, lby, SmoothY(x, y, cw, ch));
                    int Search(List<(int m, double d)> c, Func<int, bool> ok)
                    {
                        int lo = 0, hi = c.Count - 1;
                        while (lo < hi)
                        {
                            int mid = (lo + hi) / 2;
                            if (ok(c[mid].m)) hi = mid;
                            else lo = mid + 1;
                        }

                        return lo;
                    }

                    int ix = Search(cx, m => Fits(x, y, cw, ch, m, ch));
                    int iy = Search(cy, m => Fits(x, y, cw, ch, cw, m));
                    var best = CostOf(cx[ix].m, ch) <= CostOf(cw, cy[iy].m) ? (cx[ix].m, ch, cx[ix].d, 1.0) : (cw, cy[iy].m, 1.0, cy[iy].d);
                    while (ix < cx.Count - 1 && iy < cy.Count - 1)
                    {
                        if (CostOf(cx[ix].m, cy[iy].m) >= CostOf(best.Item1, best.Item2)) break;
                        if (Fits(x, y, cw, ch, cx[ix].m, cy[iy].m))
                        {
                            best = (cx[ix].m, cy[iy].m, cx[ix].d, cy[iy].d);
                            break;
                        }

                        if (CostOf(cx[ix + 1].m, cy[iy].m) <= CostOf(cx[ix].m, cy[iy + 1].m)) ix++;
                        else iy++;
                    }

                    return best;
                }

                // 区間の中の並び (左から): 範囲、大きさ、目標の解像度、変えてはいけない (共有の元)
                // となりどうしをまとめると得なら、得が大きい順にまとめる (解像度は横・縦それぞれ高い方。縮小は収まるか確かめる)
                List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)> Optimize(List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)> runs,
                    int y0, int ch, bool shrink, Func<int, bool> keep = null, Func<int, int, bool> paired = null)
                {
                    // 上下の帯にも縮小できる所が同じ幅で並ぶ区間は、あとで上下 1 つの四角形にまとまる見込みなので、四角形の分を半分に見積もる
                    // (細い縮小の区間がとなりの等倍の区間に吸われないように)
                    double C(int x0, int wd, int ax, int ay) =>
                        CostOf(ax, ay) - (paired != null && (ax < wd || ay < ch) && paired(x0, wd) ? SpriteQuadBytes * 0.5 : 0);
                    var tried = new HashSet<(int, int, int, int)>();
                    while (runs.Count > 1)
                    {
                        // 2 つ・3 つ並んだものをまとめる候補 (3 つは、間の区間をやめると両側の四角形が 1 つになる場合)
                        int bi = -1, bn = 0;
                        double bg = 0;
                        (int ax, int ay, double dx, double dy) bm = default;
                        for (int n = 2; n <= 3; n++)
                            for (int i = 0; i + n <= runs.Count; i++)
                            {
                                int W = 0;
                                double dx = 0, dy = 0, before = 0;
                                bool lk = false;
                                bool kept = false;
                                for (int k = i; k < i + n; k++)
                                {
                                    if (keep != null && keep(runs[k].x0)) kept = true;
                                    W += runs[k].w;
                                    dx = Math.Max(dx, runs[k].dx);
                                    dy = Math.Max(dy, runs[k].dy);
                                    lk |= runs[k].lk;
                                    before += C(runs[k].x0, runs[k].w, runs[k].ax, runs[k].ay);
                                }

                                if (kept) continue; // 手動で決めた区間はまとめない
                                int mx = Texels(W, dx, fb), my = Texels(ch, dy, fb);
                                if ((mx != W || my != ch) && lk) continue;
                                if (tried.Contains((runs[i].x0, W, mx, my))) continue;
                                double g = before - C(runs[i].x0, W, mx, my);
                                if (g > bg)
                                {
                                    bg = g;
                                    bi = i;
                                    bn = n;
                                    bm = (mx, my, dx, dy);
                                }
                            }

                        if (bi < 0) break;
                        int WW = 0;
                        double cost0 = 0;
                        bool lk2 = false;
                        for (int k = bi; k < bi + bn; k++)
                        {
                            WW += runs[k].w;
                            cost0 += C(runs[k].x0, runs[k].w, runs[k].ax, runs[k].ay);
                            lk2 |= runs[k].lk;
                        }

                        int X0 = runs[bi].x0;
                        if (shrink && (bm.ax < WW || bm.ay < ch) && !Fits(X0, y0, WW, ch, bm.ax, bm.ay))
                        {
                            tried.Add((X0, WW, bm.ax, bm.ay));
                            // 収まらなければ、まとめた範囲で収まる一番小さいもの
                            var alt = BestShrink(X0, y0, WW, ch, bm.dx, bm.dy);
                            if (cost0 - C(X0, WW, alt.ax, alt.ay) <= 0) continue;
                            bm = alt;
                        }

                        runs[bi] = (X0, WW, bm.ax, bm.ay, bm.dx, bm.dy, lk2);
                        runs.RemoveRange(bi + 1, bn - 1);
                    }

                    return runs;
                }

                // 縮小の区間の分け方を、帯の中の全部の分け方から一番小さくなるものに (動的計画法)。となりと 1 つにまとめるときの大きさは
                // 横・縦それぞれ高い方の解像度で、収まらなければ片方だけ縮める・等倍
                List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)> OptimizeDP(List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)> runs,
                    int y0, int ch, Func<int, bool> keep, Func<int, int, bool> paired)
                {
                    int n = runs.Count;
                    if (n <= 1) return runs;
                    double C(int x0, int wd, int ax, int ay) =>
                        CostOf(ax, ay) - (paired != null && (ax < wd || ay < ch) && paired(x0, wd) ? SpriteQuadBytes * 0.5 : 0);
                    var best = new double[n + 1];
                    var from = new int[n + 1];
                    var pick = new (int ax, int ay, double dx, double dy, bool lk)[n + 1];
                    for (int j = 1; j <= n; j++)
                    {
                        best[j] = double.MaxValue;
                        int W = 0;
                        double dx = 0, dy = 0;
                        bool lk = false, kept = false;
                        for (int i = j - 1; i >= 0; i--)
                        {
                            var r = runs[i];
                            W += r.w;
                            dx = Math.Max(dx, r.dx);
                            dy = Math.Max(dy, r.dy);
                            lk |= r.lk;
                            kept |= keep != null && keep(r.x0);
                            if (kept && j - i > 1) break; // 手動で決めた区間はまとめない
                            int x0 = r.x0, mx, my;
                            double ddx = dx, ddy = dy;
                            if (j - i == 1)
                            {
                                mx = r.ax;
                                my = r.ay;
                            }
                            else
                            {
                                mx = Texels(W, dx, fb);
                                my = Texels(ch, dy, fb);
                                if ((mx != W || my != ch) && lk)
                                {
                                    mx = W;
                                    my = ch;
                                    ddx = ddy = 1;
                                }
                                // この大きさで収まっても今までの分け方より小さくならなければ、調べなくてよい (収まらないときの大きさは、これより大きい)
                                else if (best[i] + C(x0, W, mx, my) >= best[j]) continue;
                                else if ((mx < W || my < ch) && !Fits(x0, y0, W, ch, mx, my))
                                {
                                    // 両方縮めて収まらなければ、片方だけ縮める・等倍のうち収まる一番小さいもの
                                    var opts = new List<(int ax, int ay, double dx, double dy)>();
                                    if (mx < W && Fits(x0, y0, W, ch, mx, ch)) opts.Add((mx, ch, dx, 1));
                                    if (my < ch && Fits(x0, y0, W, ch, W, my)) opts.Add((W, my, 1, dy));
                                    opts.Add((W, ch, 1, 1));
                                    var o = opts.OrderBy(q => C(x0, W, q.ax, q.ay)).First();
                                    mx = o.ax;
                                    my = o.ay;
                                    ddx = o.dx;
                                    ddy = o.dy;
                                }
                            }

                            double c = best[i] + C(x0, W, mx, my);
                            if (c < best[j])
                            {
                                best[j] = c;
                                from[j] = i;
                                pick[j] = (mx, my, ddx, ddy, lk);
                            }
                        }
                    }

                    var res = new List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)>();
                    for (int j = n; j > 0; j = from[j])
                    {
                        int i = from[j];
                        int W = 0;
                        for (int k = i; k < j; k++) W += runs[k].w;
                        res.Add((runs[i].x0, W, pick[j].ax, pick[j].ay, pick[j].dx, pick[j].dy, pick[j].lk));
                    }

                    res.Reverse();
                    return res;
                }

                bool AnyNoShrink(int x, int y, int cw, int ch)
                {
                    var (a0, b0, a1, b1) = Clip(x, y, cw, ch);
                    for (int yy = b0; yy < b1; yy++)
                        for (int xx = a0; xx < a1; xx++)
                            if (p.noShrink[yy * w + xx]) return true;
                    return false;
                }

                if (p.shrinkTolerance >= 0 || p.AnyEdit(SVCEditKind.Shrink, true))
                {
                    var perPiece = new List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)>[pieces.Count];
                    var firstRuns = new List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)>[pieces.Count];
                    var forcedPer = new HashSet<int>[pieces.Count];
                    System.Threading.Tasks.Parallel.For(0, pieces.Count, pi =>
                    {
                        var pc = pieces[pi];
                        var runs = new List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)>();
                        var forcedX = new HashSet<int>();
                        foreach (var (x, cwid) in Chunks(pc.x0, pc.w))
                        {
                            bool lk = Guarded(pc.y0, x, cwid);
                            // ブロックの指定: しない → そのまま (変えない印)、する → 許容色変化量を超えても縮小 (収まらなければ 1/2)
                            int st = p.EditState(SVCEditKind.Shrink, x, pc.y0, cwid, pc.h);
                            if (st < 0) lk = true;
                            // 1 回目を描き戻すと許容誤差を超えた縮小の所は、通常の記録にする (手で「する」と決めた所は除く)
                            if (st == 0 && p.noShrink != null && AnyNoShrink(x, pc.y0, cwid, pc.h)) lk = true;
                            var b = lk || (st == 0 && p.shrinkTolerance < 0) ? (cwid, pc.h, 1.0, 1.0) : BestShrink(x, pc.y0, cwid, pc.h, 0, 0);
                            if (st > 0 && !lk && b.Item1 == cwid && b.Item2 == pc.h)
                                b = (Texels(cwid, 0.5, fb), Texels(pc.h, 0.5, fb), 0.5, 0.5);
                            if (st != 0) forcedX.Add(x);
                            runs.Add((x, cwid, b.Item1, b.Item2, b.Item3, b.Item4, lk));
                        }

                        firstRuns[pi] = runs;
                        forcedPer[pi] = forcedX;
                    });

                    // 縮小できる幅ごとの区間 (帯の上端・下端で引く)
                    var shrStart = new HashSet<(int x, int y, int w)>();
                    var shrEnd = new HashSet<(int x, int y, int w)>();
                    for (int pi = 0; pi < pieces.Count; pi++)
                        foreach (var r in firstRuns[pi])
                            if (!r.lk && (r.ax < r.w || r.ay < pieces[pi].h))
                            {
                                shrStart.Add((r.x0, pieces[pi].y0, r.w));
                                shrEnd.Add((r.x0, pieces[pi].y0 + pieces[pi].h, r.w));
                            }

                    System.Threading.Tasks.Parallel.For(0, pieces.Count, pi =>
                    {
                        var pc = pieces[pi];
                        var runs = firstRuns[pi];
                        var forcedX = forcedPer[pi];
                        var chunks0 = runs.Select(r => (r.x0, r.w)).ToList();
                        bool Paired(int x0, int wd)
                        {
                            bool any = false;
                            foreach (var c in chunks0)
                            {
                                if (c.x0 < x0 || c.x0 + c.w > x0 + wd) continue;
                                any = true;
                                if (!shrStart.Contains((c.x0, pc.y0 + pc.h, c.w)) && !shrEnd.Contains((c.x0, pc.y0, c.w))) return false;
                            }

                            return any;
                        }

                        perPiece[pi] = OptimizeDP(runs, pc.y0, pc.h, forcedX.Count > 0 ? forcedX.Contains : null, Paired);
                    });

                    var outPieces = new List<(int x0, int y0, int w, int h)>();
                    for (int pi = 0; pi < pieces.Count; pi++)
                        foreach (var r in perPiece[pi])
                        {
                            outPieces.Add((r.x0, pieces[pi].y0, r.w, pieces[pi].h));
                            tex.Add((r.ax, r.ay));
                        }

                    pieces = outPieces;
                }
                else tex.AddRange(pieces.Select(q => (q.w, q.h)));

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
                    var outT = new List<(int ax, int ay)>();
                    var outM = new List<int>();

                    // alt の色違いを、範囲の絵 (のりしろの 1 画素を含む) がほとんど同じものどうしにまとめる
                    List<int> SameOwn(int alt, int x0, int y0, int rw, int rh)
                    {
                        const float Same = 8f / 255f;
                        var groups = new List<(int k, int mask)>();
                        for (int k = 0; k < KV; k++)
                        {
                            if ((alt >> k & 1) == 0) continue;
                            int g = groups.FindIndex(q =>
                            {
                                for (int y = Math.Max(0, y0 - 1); y < Math.Min(h, y0 + rh + 1); y++)
                                    for (int x = Math.Max(0, x0 - 1); x < Math.Min(w, x0 + rw + 1); x++)
                                    {
                                        Color32 a = work[q.k][y * w + x], b = work[k][y * w + x];
                                        if (Math.Abs(a.a - b.a) > Same * 255f) return false;
                                        float fa = a.a / 65025f, fb = b.a / 65025f;
                                        if (Math.Abs(a.r * fa - b.r * fb) > Same || Math.Abs(a.g * fa - b.g * fb) > Same || Math.Abs(a.b * fa - b.b * fb) > Same) return false;
                                    }

                                return true;
                            });
                            if (g < 0) groups.Add((k, 1 << k));
                            else groups[g] = (groups[g].k, groups[g].mask | 1 << k);
                        }

                        return groups.Select(q => q.mask).ToList();
                    }

                    // 先に幅 B ごとの候補を調べる: 違う画素 (ほかの色違いから予測できない) が多く、さらに予測との差 (RMS) が
                    // 「同一箇所の許容誤差」を超える色違い。超えたブロックのとなり (左右・上下) は、許容誤差を「まわりも固有とみなす度合い」
                    // だけ厳しくする (同じ箇所が僅かに違うだけのブロックを色違いごとにしない・本当に違う所はまわりも拾う)
                    var chunkAlt = new Dictionary<(int, int), int>();
                    var blobs = ConfirmedVariantBlobs(variantDiff, p.variantResidual, w, h, p.sameSpotTolerance);
                    var chunkInfo = new List<(int pi, int x0, int y0, int w, int h, int cand, float[] rms)>();
                    for (int pi = 0; pi < pieces.Count; pi++)
                    {
                        var pc = pieces[pi];
                        if (ResizedP(pi)) continue;
                        for (int x = pc.x0; x < pc.x0 + pc.w; x += B)
                        {
                            int cwid = Math.Min(B, pc.x0 + pc.w - x);
                            var rms = new float[KV];
                            int alt = 0;
                            bool guarded = false;
                            foreach (var g in guard)
                                if (g.y0 == pc.y0 && g.x0 < x + cwid && g.x0 + B > x) guarded = true;
                            for (int k = 0; k < KV; k++) rms[k] = float.MaxValue;
                            if (!guarded)
                            {
                                // 不透明な画素のうち、色違いごとに違う画素の数と、予測した色との差の 2 乗和
                                int opaque = 0;
                                var cnt = new int[KV];
                                var sq = new double[KV];
                                for (int y = pc.y0; y < pc.y0 + pc.h; y++)
                                    for (int xx = x; xx < x + cwid; xx++)
                                    {
                                        int q = y * w + xx;
                                        bool any = false;
                                        for (int k = 0; k < work.Length && !any; k++) any = work[k][q].a > 0;
                                        if (!any) continue;
                                        opaque++;
                                        for (int k = 0; k < KV; k++)
                                        {
                                            if (variantDiff[k][q]) cnt[k]++;
                                            if (p.variantResidual != null) sq[k] = Math.Max(sq[k], p.variantResidual[k][q]);
                                        }
                                    }

                                for (int k = 0; k < KV; k++)
                                    if (cnt[k] >= 16 && cnt[k] >= opaque * 0.15f * AreaRef / (B * B)) alt |= 1 << k; // 面積の割合は 16 x 16 基準
                                if (alt != 0 && p.variantResidual != null)
                                    for (int k = 0; k < KV; k++) rms[k] = (float)sq[k]; // 目立ち度の最大
                            }

                            chunkInfo.Add((pi, x, pc.y0, cwid, pc.h, alt, rms));
                        }
                    }

                    var exceed = chunkInfo.Select(c =>
                    {
                        int e = 0;
                        for (int k = 0; k < KV; k++)
                            if ((c.cand >> k & 1) != 0 && c.rms[k] > p.sameSpotTolerance) e |= 1 << k;
                        return e;
                    }).ToArray();
                    for (int i = 0; i < chunkInfo.Count; i++)
                    {
                        var c = chunkInfo[i];
                        int alt = exceed[i];
                        int near = 0;
                        for (int j = 0; j < chunkInfo.Count; j++)
                        {
                            if (j == i || exceed[j] == 0) continue;
                            var d = chunkInfo[j];
                            bool touchX = (d.x0 + d.w == c.x0 || c.x0 + c.w == d.x0) && d.y0 < c.y0 + c.h && c.y0 < d.y0 + d.h;
                            bool touchY = (d.y0 + d.h == c.y0 || c.y0 + c.h == d.y0) && d.x0 < c.x0 + c.w && c.x0 < d.x0 + d.w;
                            if (touchX || touchY) near |= exceed[j];
                        }

                        for (int k = 0; k < KV; k++)
                            if ((near >> k & 1) != 0 && (c.cand >> k & 1) != 0 && c.rms[k] > p.sameSpotTolerance) alt |= 1 << k;
                        // 明らかにものが違う塊 (バッジなど) が 1 画素でもかかる色違いも、そのブロックを専用にする
                        bool guardedC = guard.Any(g => g.y0 == c.y0 && g.x0 < c.x0 + c.w && g.x0 + B > c.x0);
                        // ブロックの指定 (色違い特有)
                        for (int k = 0; k < KV; k++)
                        {
                            int st = p.EditState(SVCEditKind.VariantOwn, c.x0, c.y0, c.w, c.h, k);
                            if (st > 0 && !guardedC) alt |= 1 << k;
                            else if (st < 0) alt &= ~(1 << k);
                        }

                        // (共有の元のブロックは変えない: 共有先が指す元が専用になると、共有の元がアトラスから消える)
                        if (blobs != null && !guardedC)
                            for (int k = 0; k < KV; k++)
                            {
                                if ((alt >> k & 1) != 0 || p.EditState(SVCEditKind.VariantOwn, c.x0, c.y0, c.w, c.h, k) < 0) continue;
                                for (int y = c.y0; y < c.y0 + c.h && (alt >> k & 1) == 0; y++)
                                    for (int xx = c.x0; xx < c.x0 + c.w; xx++)
                                        if (blobs[k][y * w + xx])
                                        {
                                            alt |= 1 << k;
                                            break;
                                        }
                            }

                        chunkAlt[(c.pi, c.x0)] = alt;
                    }

                    for (int pi = 0; pi < pieces.Count; pi++)
                    {
                        var pc = pieces[pi];
                        if (ResizedP(pi))
                        {
                            outP.Add(pc);
                            outT.Add(tex[pi]);
                            outM.Add(0);
                            continue;
                        }

                        // 幅 B ごとに、絵が大きく違う色違い (違う画素が不透明な画素の 15 % 以上かつ 16 画素以上)
                        var runs = new List<(int x0, int w, int alt)>();
                        for (int x = pc.x0; x < pc.x0 + pc.w; x += B)
                        {
                            int cwid = Math.Min(B, pc.x0 + pc.w - x);
                            int alt = chunkAlt[(pi, x)];

                            if (runs.Count > 0 && runs[runs.Count - 1].alt == alt) runs[runs.Count - 1] = (runs[runs.Count - 1].x0, runs[runs.Count - 1].w + cwid, alt);
                            else runs.Add((x, cwid, alt));
                        }

                        foreach (var r in runs)
                        {
                            if (r.alt != all)
                            {
                                outP.Add((r.x0, pc.y0, r.w, pc.h));
                                outT.Add((r.w, pc.h));
                                outM.Add(r.alt == 0 ? 0 : all & ~r.alt);
                            }

                            // 同じ絵の色違いどうしは、1 つのブロックを使う
                            foreach (int m in SameOwn(r.alt, r.x0, pc.y0, r.w, pc.h))
                            {
                                outP.Add((r.x0, pc.y0, r.w, pc.h));
                                outT.Add((r.w, pc.h));
                                outM.Add(m);
                            }
                        }
                    }

                    pieces = outP;
                    tex = outT;
                    masks = outM;
                }

                // 色違いを除いて共有したブロック: 除いた色違いの専用のブロックを、共有先の位置に置く
                foreach (var sh in shares)
                    for (int k = 0; k < 31; k++)
                        if ((sh.exc >> k & 1) != 0)
                        {
                            pieces.Add((sh.x0, sh.y0, sh.m * B, B));
                            tex.Add((sh.m * B, B));
                            masks.Add(1 << k);
                        }

                // ---- 圧縮してみて選んだ記録のしかた (ResolutionPick): その範囲を区間から切り出す。最後 (詰める直前) に加える
                var picked = new List<Pick>();
                if (p.picks != null)
                    foreach (var pk in p.picks)
                    {
                        int i = pieces.FindIndex(q => q.y0 == pk.y0 && q.h == pk.h && q.x0 <= pk.x0 && q.x0 + q.w >= pk.x0 + pk.w);
                        if (i < 0 || ResizedP(i) || masks[i] != 0 || Guarded(pk.y0, pk.x0, pk.w)) continue;
                        if (p.edits != null && (p.EditState(SVCEditKind.Magnify, pk.x0, pk.y0, pk.w, pk.h) != 0 || p.EditState(SVCEditKind.Shrink, pk.x0, pk.y0, pk.w, pk.h) != 0)) continue;
                        var pc = pieces[i];
                        int m = masks[i], xe = pk.x0 + pk.w;
                        pieces.RemoveAt(i);
                        tex.RemoveAt(i);
                        masks.RemoveAt(i);
                        void Rest(int x0, int wd)
                        {
                            if (wd <= 0) return;
                            pieces.Insert(i, (x0, pc.y0, wd, pc.h));
                            tex.Insert(i, (wd, pc.h));
                            masks.Insert(i, m);
                        }

                        Rest(xe, pc.x0 + pc.w - xe);
                        Rest(pc.x0, pk.x0 - pc.x0);
                        picked.Add(pk);
                    }

                // ---- 複雑な箇所を拡大記録: 描き戻した誤差で選んだ向き (MeasuredRefine の magnifyPick) とブロックの指定だけを、
                // 倍率の解像度にして入れる (縦横・横だけ・縦だけ。描くときは複数のテクセルの平均になり、インデックスの圧縮のノイズが目立たなくなる)
                if (p.magnifyPick != null || p.AnyEdit(SVCEditKind.Magnify, true))
                {
                    double mf = Math.Max(1.01, p.magnifyFactor);
                    // もう i 段上: のりしろ込みで、圧縮のブロック i 個分だけ大きいセルを使い切る倍率
                    double Finer(int i) => i == 0 ? mf : (CellSize(Texels(B, mf, fb), fb) + i * fb - Pad) / (double)B;
                    // 段 (magnifyPick の bit 4 から上) が i 以上の画素が半分以上ある、一番大きい i
                    int StepAt(int x, int y, int cw, int ch)
                    {
                        var (a0, b0, a1, b1) = Clip(x, y, cw, ch);
                        var c = new int[64];
                        for (int yy = b0; yy < b1; yy++)
                            for (int xx = a0; xx < a1; xx++) c[p.magnifyPick[yy * w + xx] >> 2]++;
                        int sum = 0, i = c.Length - 1;
                        for (; i > 0; i--)
                            if (2 * (sum += c[i]) >= (a1 - a0) * (b1 - b0)) break;
                        return i;
                    }

                    bool measured = p.magnifyPick != null;
                    // 描き戻した誤差で選んだ向き (範囲の画素の半分以上に印があれば)
                    bool Picked(int x, int y, int cw, int ch, int bit)
                    {
                        var (a0, b0, a1, b1) = Clip(x, y, cw, ch);
                        int c = 0, n = 0;
                        for (int yy = b0; yy < b1; yy++)
                            for (int xx = a0; xx < a1; xx++)
                            {
                                n++;
                                if ((p.magnifyPick[yy * w + xx] & bit) != 0) c++;
                            }

                        return n > 0 && c * 2 >= n;
                    }
                    var outP = new List<(int x0, int y0, int w, int h)>();
                    var outT = new List<(int ax, int ay)>();
                    var outM = new List<int>();
                    for (int pi = 0; pi < pieces.Count; pi++)
                    {
                        var pc = pieces[pi];
                        if (ResizedP(pi))
                        {
                            outP.Add(pc);
                            outT.Add(tex[pi]);
                            outM.Add(masks[pi]);
                            continue;
                        }

                        var runs = new List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)>();
                        var forcedM = new HashSet<int>();
                        // 共有の元のブロックは 1 つの単位にする (単位の境目を元のブロックの境目に合わせ、元のブロックの中の境目は消す)
                        var cuts = new SortedSet<int>(Chunks(pc.x0, pc.w).Select(c => c.x)) { pc.x0 + pc.w };
                        foreach (var g in guard)
                            if (g.y0 == pc.y0 && g.x0 < pc.x0 + pc.w && g.x0 + B > pc.x0)
                            {
                                cuts.RemoveWhere(c => c > g.x0 && c < g.x0 + B);
                                if (g.x0 > pc.x0) cuts.Add(g.x0);
                                if (g.x0 + B < pc.x0 + pc.w) cuts.Add(g.x0 + B);
                            }

                        // 区間の両端は必ず残す (元のブロックが区間の端をはみ出しても、端の切れ目は消さない)
                        cuts.RemoveWhere(c => c < pc.x0 || c > pc.x0 + pc.w);
                        cuts.Add(pc.x0);
                        cuts.Add(pc.x0 + pc.w);
                        var cutList = cuts.ToList();
                        var units = new List<(int x, int w)>();
                        for (int ci = 0; ci + 1 < cutList.Count; ci++) units.Add((cutList[ci], cutList[ci + 1] - cutList[ci]));
                        foreach (var (x, cwid) in units)
                        {
                            // 共有の元も拡大してよい (共有するブロックも同じ拡大したテクセルを指す)。ただし拡大の単位 (chunkW) が
                            // ブロックの位置とずれていて、元のブロックが単位をまたぐと倍率の違う区間に分かれるので、そのときは拡大しない
                            bool lk = guard.Any(g => g.y0 == pc.y0 && g.x0 < x + cwid && g.x0 + B > x && (g.x0 < x || g.x0 + B > x + cwid));
                            double dx, dy;
                            if (measured)
                            {
                                double up = lk ? mf : Finer(StepAt(x, pc.y0, cwid, pc.h));
                                dx = !lk && Picked(x, pc.y0, cwid, pc.h, 1) ? up : 1;
                                dy = !lk && Picked(x, pc.y0, cwid, pc.h, 2) ? up : 1;
                            }
                            else dx = dy = 1;

                            // ブロックの指定: する → 縦横とも拡大、しない → そのまま
                            int mst = p.EditState(SVCEditKind.Magnify, x, pc.y0, cwid, pc.h);
                            if (mst > 0 && !lk) dx = dy = mf;
                            else if (mst < 0) dx = dy = 1;
                            if (mst != 0) forcedM.Add(x);
                            runs.Add((x, cwid, Texels(cwid, dx, fb), Texels(pc.h, dy, fb), dx, dy, lk));
                        }

                        foreach (var r in Optimize(runs, pc.y0, pc.h, false, forcedM.Count > 0 ? forcedM.Contains : null))
                        {
                            outP.Add((r.x0, pc.y0, r.w, pc.h));
                            outT.Add((r.ax, r.ay));
                            outM.Add(masks[pi]);
                        }
                    }

                    pieces = outP;
                    tex = outT;
                    masks = outM;
                }

                // ---- 縦にまとめる: すぐ上の帯に同じ範囲・同じ向き (縮小どうし・拡大どうし) の大きさを変えた区間があり、
                // まとめると得なら 1 つにする (縮小は、まとめた範囲で収まる一番小さい大きさ)
                {
                    // 共有の元を含む区間はまとめない (共有するブロックが元の帯の区間を指すため)
                    bool HasSource(int i) => guard.Any(g => g.y0 == pieces[i].y0 && g.x0 < pieces[i].x0 + pieces[i].w && g.x0 + B > pieces[i].x0);
                    int Kind(int i) => !ResizedP(i) || HasSource(i) ? 0 : tex[i].ax <= pieces[i].w && tex[i].ay <= pieces[i].h ? 1 : tex[i].ax >= pieces[i].w && tex[i].ay >= pieces[i].h ? 2 : 0;
                    bool merged = true;
                    while (merged)
                    {
                        merged = false;
                        var at = new Dictionary<(int x0, int w, int y0, int m), int>();
                        for (int i = 0; i < pieces.Count; i++)
                            if (Kind(i) != 0)
                                at[(pieces[i].x0, pieces[i].w, pieces[i].y0, masks[i])] = i;
                        var drop = new HashSet<int>();
                        foreach (var i in at.Values.OrderBy(i => pieces[i].y0).ToList())
                        {
                            if (drop.Contains(i)) continue;
                            var a = pieces[i];
                            if (!at.TryGetValue((a.x0, a.w, a.y0 + a.h, masks[i]), out int j) || drop.Contains(j) || j == i || Kind(j) != Kind(i)) continue;
                            var b = pieces[j];
                            int H = a.h + b.h;
                            double dx = Math.Max(tex[i].ax / (double)a.w, tex[j].ax / (double)b.w);
                            (int ax, int ay) m;
                            if (Kind(i) == 1)
                            {
                                // 横はそのまま (大きい方)、縦はまとめた高さで収まる一番小さいもの
                                int ax = Math.Max(tex[i].ax, tex[j].ax);
                                var cy = ShrinkCounts(H, 0, SmoothY(a.x0, a.y0, a.w, H));
                                int lo = 0, hi = cy.Count - 1;
                                while (lo < hi)
                                {
                                    int mid = (lo + hi) / 2;
                                    if (Fits(a.x0, a.y0, a.w, H, ax, cy[mid].m)) hi = mid;
                                    else lo = mid + 1;
                                }

                                m = (ax, cy[lo].m);
                                if (lo == cy.Count - 1 && !Fits(a.x0, a.y0, a.w, H, ax, H)) continue;
                            }
                            else m = (Texels(a.w, dx, fb), Texels(H, Math.Max(tex[i].ay / (double)a.h, tex[j].ay / (double)b.h), fb));
                            if ((m.ax == a.w && m.ay == H) || m.ax > MaxTexels || m.ay > MaxTexels) continue;
                            if (CostOf(m.ax, m.ay) >= CostOf(tex[i].ax, tex[i].ay) + CostOf(tex[j].ax, tex[j].ay)) continue;
                            pieces[i] = (a.x0, a.y0, a.w, H);
                            tex[i] = m;
                            drop.Add(j);
                            merged = true;
                        }

                        DropPieces(drop);
                    }
                }

                // 区間 (と、そのテクセル数・色違いの印) を取り除く
                void DropPieces(HashSet<int> remove)
                {
                    if (remove.Count == 0) return;
                    var keep = Enumerable.Range(0, pieces.Count).Where(i => !remove.Contains(i)).ToList();
                    pieces = keep.Select(i => pieces[i]).ToList();
                    tex = keep.Select(i => tex[i]).ToList();
                    masks = keep.Select(i => masks[i]).ToList();
                }

                // ---- 区間の端の共有 (左右の線対称に合わせた並びのとき): 帯の区間の端 (ブロック 1 つに満たない幅で、ブロックの共有では
                // 調べない所。袖の外側など) は、対称な位置の範囲がアトラスに入る区間の中にあり、共有の許容誤差以内なら、その区間を反転して指す
                var edgeDups = new List<(int x0, int y0, int w, int h, int sx)>(); // sx = 対称な位置の範囲の左端 (同じ高さ)
                if (p.share && p.mirrorStrict && p.mirrorX >= 0 && p.cache?.cmp != null)
                {
                    var cmpE = p.cache.cmp;
                    var cmpEB = p.cache.cmpB;
                    float tolE = Mathf.Clamp(p.tolerance, 0f, 0.15f);
                    float tE = Math.Min(1f, Mathf.Clamp01(p.noiseTolerance) * 2);
                    int A = p.mirrorX, half = (A + 1) / 2, KE = cmpE.Length;
                    bool HasSourceE(int i) => guard.Any(g => g.y0 == pieces[i].y0 && g.x0 < pieces[i].x0 + pieces[i].w && g.x0 + B > pieces[i].x0);
                    bool Plain(int i) => !ResizedP(i) && masks[i] == 0;
                    float Err(float[] f, int x1, int y1, int x2, int y2, float[] d)
                    {
                        bool in1 = x1 >= 0 && y1 >= 0 && x1 < w && y1 < h, in2 = x2 >= 0 && y2 >= 0 && x2 < w && y2 < h;
                        int o1 = (y1 * w + x1) * 4, o2 = (y2 * w + x2) * 4;
                        float a1 = in1 ? f[o1 + 3] : 0, a2 = in2 ? f[o2 + 3] : 0;
                        if (a1 <= 0 && a2 <= 0)
                        {
                            d[0] = d[1] = d[2] = d[3] = 0;
                            return 0;
                        }

                        float am = (a1 + a2) * 0.5f, e = 0;
                        for (int c = 0; c < 3; c++)
                        {
                            d[c] = ((in1 ? f[o1 + c] : 0) - (in2 ? f[o2 + c] : 0)) * am;
                            e += d[c] * d[c];
                        }

                        d[3] = a1 - a2;
                        return e + d[3] * d[3];
                    }

                    // 共有の判定 (Close と同じ考え): 周り 1px も含めて、色違いごとに 不透明の割合 × RMS と、ずれの平均が許容誤差以内
                    bool CloseMirror(int x0, int y0, int cw, int ch)
                    {
                        int N = (cw + 2) * (ch + 2);
                        var d = new float[4];
                        var db = new float[4];
                        for (int k = 0; k < KE; k++)
                        {
                            double sum = 0;
                            int opq = 0;
                            var bias = new double[4];
                            for (int j = -1; j <= ch; j++)
                                for (int i = -1; i <= cw; i++)
                                {
                                    int x = x0 + i, y = y0 + j, mxp = A - x;
                                    float e = Err(cmpE[k], x, y, mxp, y, d);
                                    if (tE > 0 && cmpEB != null) e += (Err(cmpEB[k], x, y, mxp, y, db) - e) * tE;
                                    sum += e;
                                    for (int c = 0; c < 4; c++) bias[c] += d[c];
                                    bool o1 = x >= 0 && y >= 0 && x < w && y < h && cmpE[k][(y * w + x) * 4 + 3] > 0;
                                    bool o2 = mxp >= 0 && y >= 0 && mxp < w && y < h && cmpE[k][(y * w + mxp) * 4 + 3] > 0;
                                    if (o1 || o2) opq++;
                                }

                            if (sum > (double)tolE * tolE * 4 * N * ((double)N / Math.Max(1, opq)) + 1e-9) return false;
                            foreach (double b in bias)
                                if (Math.Abs(b) > tolE / 3.0 * N + 1e-9) return false;
                        }

                        return true;
                    }

                    var dropE = new HashSet<int>();
                    for (int di = 0; di < pieces.Count; di++)
                    {
                        var dp = pieces[di];
                        if (dp.w >= B || dp.x0 < half || !Plain(di) || HasSourceE(di)) continue;
                        int sx0 = A - (dp.x0 + dp.w - 1), sx1 = A - dp.x0; // 対称な位置の範囲 [sx0, sx1]
                        int si = -1;
                        for (int q = 0; q < pieces.Count; q++)
                        {
                            var sp = pieces[q];
                            if (q != di && sp.y0 == dp.y0 && sp.h == dp.h && sp.x0 <= sx0 && sx1 < sp.x0 + sp.w && Plain(q) && !dropE.Contains(q))
                            {
                                si = q;
                                break;
                            }
                        }

                        if (si < 0) continue;
                        bool ok = CloseMirror(dp.x0, dp.y0, dp.w, dp.h);
                        ShareDiag?.AppendLine($"    edgeshare {dp.x0},{dp.y0} {dp.w}x{dp.h} <- {pieces[si].x0},{pieces[si].y0} {ok}");
                        if (!ok) continue;
                        dropE.Add(di);
                        edgeDups.Add((dp.x0, dp.y0, dp.w, dp.h, sx0));
                    }

                    DropPieces(dropE);
                }

                // ---- 縮小した区間の共有: 縮小した区間どうしで大きさが同じものを候補にし、片方 (元) のテクセルをそのまま・左右反転・
                // 上下反転・180° 回転して描いても、もう片方のどの画素・チャンネルも「許容色変化量」以上違わなければ、共有先の区間は
                // アトラスに入れず、元の区間を指す (拡大した区間の共有と同じ)。線対称な絵なら対称な位置の区間どうしが共有になる
                var shrinkDups = new List<(int x0, int y0, int w, int h, (int x0, int y0) src, int t)>();
                if (p.share)
                {
                    bool Shrunk(int i) => ResizedP(i) && tex[i].ax <= pieces[i].w && tex[i].ay <= pieces[i].h && masks[i] == 0;
                    bool HasSourceS(int i) => guard.Any(g => g.y0 == pieces[i].y0 && g.x0 < pieces[i].x0 + pieces[i].w && g.x0 + B > pieces[i].x0);
                    var cand = Enumerable.Range(0, pieces.Count).Where(Shrunk).ToList();
                    var drop = new HashSet<int>();
                    var srcUsed = new HashSet<int>();
                    // 対称な位置にあるものから試す (線対称の絵でつながって見えやすい)。そのあとは近い順
                    int[] Orients(int di, int si)
                    {
                        var dp = pieces[di];
                        var sp = pieces[si];
                        var list = new List<int>();
                        if (p.mirrorX >= 0 && sp.x0 == p.mirrorX - dp.x0 - dp.w + 1 && sp.y0 == dp.y0) list.Add(4);
                        if (p.mirrorY >= 0 && sp.y0 == p.mirrorY - dp.y0 - dp.h + 1 && sp.x0 == dp.x0) list.Add(6);
                        foreach (int t in new[] { 0, 4, 6, 2 })
                            if (!list.Contains(t)) list.Add(t);
                        return list.ToArray();
                    }

                    // 別の場所の面を使うと、区間全体の色が一様にずれて四角い色むらに見えるので、縮小そのものより厳しくする
                    float shareDE = p.shrinkDeltaE * ShrinkShareRatio;
                    foreach (int di in cand)
                    {
                        if (srcUsed.Contains(di) || HasSourceS(di)) continue;
                        var dp = pieces[di];
                        foreach (int si in cand.Where(q => q != di && !drop.Contains(q) && pieces[q].w == dp.w && pieces[q].h == dp.h)
                                     .OrderBy(q => Math.Abs(pieces[q].y0 - dp.y0) + Math.Abs(pieces[q].x0 - dp.x0)))
                        {
                            var sp = pieces[si];
                            int found = -1;
                            float best = float.MaxValue;
                            foreach (int t in Orients(di, si))
                            {
                                float mx = CrossFitMax(spm, w, h, sp.x0, sp.y0, dp.x0, dp.y0, dp.w, dp.h, tex[si].ax, tex[si].ay, t, shareDE);
                                if (mx < best) best = mx;
                                if (mx <= shareDE)
                                {
                                    found = t;
                                    break;
                                }
                            }

                            ShareDiag?.AppendLine($"    shrinkshare {dp.x0},{dp.y0} {dp.w}x{dp.h} <- {sp.x0},{sp.y0} t {found} max dE {best:F2}");
                            if (found < 0) continue;
                            drop.Add(di);
                            srcUsed.Add(si);
                            shrinkDups.Add((dp.x0, dp.y0, dp.w, dp.h, (sp.x0, sp.y0), found));
                            break;
                        }
                    }

                    DropPieces(drop);
                }

                // ---- 共有の列を、元がアトラスで 1 つの区間に収まる単位に分ける (ふつうは列のまま)
                // ---- 帯をまたいでアトラスの区間を縦にまとめる: 上下に接する等倍の区間 (色違いの印が同じ) を、横の範囲を合わせた 1 つの
                // 四角形にすると得なら (四角形 1 つ・のりしろ 2 行が減る分が、広がる透明な所の容量と描く画素数の分より大きい) まとめる。
                // 広がった所はどの区間・共有にも入っていない (= 帯の区間の外なので透明) こと。ブロックを小さくしても四角形が増えにくくなる
                {
                    var others = new List<RectInt>();
                    foreach (var sh in shares) others.Add(new RectInt(sh.x0, sh.y0, sh.m * B, B));
                    foreach (var sd in shrinkDups) others.Add(new RectInt(sd.x0, sd.y0, sd.w, sd.h));
                    foreach (var ed in edgeDups) others.Add(new RectInt(ed.x0, ed.y0, ed.w, ed.h));
                    foreach (var wd in wide) others.Add(new RectInt(wd.x0, wd.y0, wd.w, wd.h));
                    foreach (var pk in picked) others.Add(new RectInt(pk.x0, pk.y0, pk.w, pk.h));
                    bool Free(RectInt u, int a, int b)
                    {
                        foreach (var r in others)
                            if (r.Overlaps(u)) return false;
                        for (int q = 0; q < pieces.Count; q++)
                            if (q != a && q != b && new RectInt(pieces[q].x0, pieces[q].y0, pieces[q].w, pieces[q].h).Overlaps(u)) return false;
                        return true;
                    }

                    while (true)
                    {
                        int ba = -1, bb = -1;
                        double bestGain = 0;
                        RectInt bestU = default;
                        for (int a = 0; a < pieces.Count; a++)
                        {
                            if (ResizedP(a)) continue;
                            var pa = pieces[a];
                            for (int b = 0; b < pieces.Count; b++)
                            {
                                var pb = pieces[b];
                                if (b == a || pb.y0 != pa.y0 + pa.h || ResizedP(b) || masks[b] != masks[a]) continue;
                                int x0 = Math.Min(pa.x0, pb.x0), x1 = Math.Max(pa.x0 + pa.w, pb.x0 + pb.w);
                                if (Math.Min(pa.x0 + pa.w, pb.x0 + pb.w) <= Math.Max(pa.x0, pb.x0)) continue; // 横に重ならない
                                var u = new RectInt(x0, pa.y0, x1 - x0, pa.h + pb.h);
                                double gain = CostOf(pa.w, pa.h) + CostOf(pb.w, pb.h) - CostOf(u.width, u.height)
                                              - DrawPxBytes * ((double)u.width * u.height - (double)pa.w * pa.h - (double)pb.w * pb.h);
                                if (gain <= bestGain || !Free(u, a, b)) continue;
                                bestGain = gain;
                                ba = a;
                                bb = b;
                                bestU = u;
                            }
                        }

                        if (ba < 0) break;
                        pieces[ba] = (bestU.x, bestU.y, bestU.width, bestU.height);
                        tex[ba] = (bestU.width, bestU.height);
                        DropPieces(new HashSet<int> { bb });
                    }
                }

                int droppedShares = 0;
                int wideAt = edgeDups.Count;
                ResolveWide();

                // 反転して指す範囲を、上下に続いて元が 1 つの区間に収まるなら 1 つにまとめ (広がる所は透明な所だけ)、元が分かれた所で分ける
                void ResolveWide()
                {
                    int Source(int sx, int y0, int ww, int hh) => pieces.FindIndex(q => sx >= q.x0 && sx + ww <= q.x0 + q.w && y0 >= q.y0 && y0 + hh <= q.y0 + q.h) is int i && i >= 0 &&
                        masks[i] == 0 && WideScaleOk(i, sx - pieces[i].x0, y0 - pieces[i].y0, ww, hh) ? i : -1;
                    for (bool again = true; again;)
                    {
                        again = false;
                        for (int a = 0; a < wide.Count && !again; a++)
                            for (int b = 0; b < wide.Count && !again; b++)
                            {
                                var (wa, wb) = (wide[a], wide[b]);
                                if (a == b || wb.y0 != wa.y0 + wa.h || Math.Min(wa.x0 + wa.w, wb.x0 + wb.w) <= Math.Max(wa.x0, wb.x0)) continue;
                                int x0 = Math.Min(wa.x0, wb.x0), x1 = Math.Max(wa.x0 + wa.w, wb.x0 + wb.w);
                                var u = new RectInt(x0, wa.y0, x1 - x0, wa.h + wb.h);
                                if (SpriteQuadBytes <= DrawPxBytes * ((double)u.width * u.height - (double)wa.w * wa.h - (double)wb.w * wb.h)) continue;
                                if (Source(p.mirrorX - x1 + 1, u.y, u.width, u.height) < 0) continue;
                                bool free = !pieces.Any(q => new RectInt(q.x0, q.y0, q.w, q.h).Overlaps(u)) && !shares.Any(q => new RectInt(q.x0, q.y0, q.m * B, B).Overlaps(u)) &&
                                            !shrinkDups.Any(q => new RectInt(q.x0, q.y0, q.w, q.h).Overlaps(u)) && !edgeDups.Any(q => new RectInt(q.x0, q.y0, q.w, q.h).Overlaps(u));
                                for (int q = 0; q < wide.Count && free; q++)
                                    if (q != a && q != b) free = !new RectInt(wide[q].x0, wide[q].y0, wide[q].w, wide[q].h).Overlaps(u);
                                if (!free) continue;
                                wide[a] = (u.x, u.y, u.width, u.height, p.mirrorX - x1 + 1);
                                wide.RemoveAt(b);
                                again = true;
                            }
                    }

                    foreach (var wd in wide)
                        for (int s = wd.sx; s < wd.sx + wd.w;)
                        {
                            int e = wd.sx + wd.w;
                            int at = pieces.FindIndex(q => s >= q.x0 && s < q.x0 + q.w && wd.y0 >= q.y0 && wd.y0 + wd.h <= q.y0 + q.h);
                            e = at >= 0 ? Math.Min(e, pieces[at].x0 + pieces[at].w)
                                : pieces.Where(q => q.x0 > s && wd.y0 >= q.y0 && wd.y0 + wd.h <= q.y0 + q.h).Select(q => q.x0).DefaultIfEmpty(e).Min() is int nx ? Math.Min(e, nx) : e;
                            int dx = p.mirrorX - e + 1;
                            if (Source(s, wd.y0, e - s, wd.h) >= 0) edgeDups.Add((dx, wd.y0, e - s, wd.h, s));
                            else
                            {
                                // 元がアトラスにそのまま無い: 共有をやめて、共有先をアトラスに入れる
                                pieces.Add((dx, wd.y0, e - s, wd.h));
                                tex.Add((e - s, wd.h));
                                masks.Add(0);
                                droppedShares++;
                            }

                            s = e;
                        }
                }

                bool WideScaleOk(int i, int ox, int oy, int ww, int hh) =>
                    (long)ox * tex[i].ax % pieces[i].w == 0 && (long)ww * tex[i].ax % pieces[i].w == 0 && (long)oy * tex[i].ay % pieces[i].h == 0 && (long)hh * tex[i].ay % pieces[i].h == 0;
                var dupRects = new List<(int x0, int y0, int w, int pi, int ox, int oy, int t, int exc)>(); // ox, oy = 区間の中での元の左下
                // 元の区間は、そのままか拡大したもの。拡大した元を指すときは、テクセルの位置・数も同じ倍率にする
                // (半端な倍率でも、共有の位置と大きさがちょうどテクセルの境目になるなら指せる。1.5 倍で一辺 22 px → 33 テクセルなど)
                bool ScaleOk(int i, int ox, int oy, int width) =>
                    (long)ox * tex[i].ax % pieces[i].w == 0 && (long)width * tex[i].ax % pieces[i].w == 0 &&
                    (long)oy * tex[i].ay % pieces[i].h == 0 && (long)B * tex[i].ay % pieces[i].h == 0;
                int FindPiece(int sx, int sy, int width) =>
                    pieces.FindIndex(q => sy >= q.y0 && sy + B <= q.y0 + q.h && sx >= q.x0 && sx + width <= q.x0 + q.w) is int i && i >= 0 &&
                    masks[i] == 0 && ScaleOk(i, sx - pieces[i].x0, sy - pieces[i].y0, width) ? i : -1;
                foreach (var sh in shares)
                {
                    int pi = FindPiece(sh.sx, sh.sy, sh.m * B);
                    if (pi >= 0)
                    {
                        dupRects.Add((sh.x0, sh.y0, sh.m * B, pi, sh.sx - pieces[pi].x0, sh.sy - pieces[pi].y0, sh.t, sh.exc));
                        continue;
                    }

                    // 元がアトラスで分かれた (元の列の途中を拡大・縮小したなど): 1 つの区間に収まる一番長い続きごとに分ける
                    // (ブロックごとに分けると、列の長さだけ四角形が増える)
                    bool forward = (sh.t & 7) == 0 || (sh.t & 7) == 6 || (sh.t & 1) != 0;
                    int SrcX(int k0, int len) => forward ? sh.sx + k0 * B : sh.sx + (sh.m - k0 - len) * B;
                    for (int k = 0; k < sh.m;)
                    {
                        int len = 1;
                        int pr = -1;
                        for (int L = sh.m - k; L >= 2 && pr < 0; L--)
                        {
                            pr = FindPiece(SrcX(k, L), sh.sy, L * B);
                            if (pr >= 0) len = L;
                        }

                        if (pr >= 0)
                        {
                            int sxr = SrcX(k, len);
                            dupRects.Add((sh.x0 + k * B, sh.y0, len * B, pr, sxr - pieces[pr].x0, sh.sy - pieces[pr].y0, sh.t, sh.exc));
                            k += len;
                            continue;
                        }

                        int sx = SrcX(k, 1);
                        int pk = FindPiece(sx, sh.sy, B);
                        int kb = k++;
                        if (pk < 0)
                        {
                            // 元がアトラスにそのまま無い (ブロックの指定で元が縮小・色違い特有になったなど): 共有をやめて、共有先をアトラスに入れる
                            int allV = (1 << Math.Max(1, p.pm.Length)) - 1;
                            pieces.Add((sh.x0 + kb * B, sh.y0, B, B));
                            tex.Add((B, B));
                            masks.Add(sh.exc == 0 ? 0 : allV & ~sh.exc);
                            droppedShares++;
                            continue;
                        }

                        dupRects.Add((sh.x0 + kb * B, sh.y0, B, pk, sx - pieces[pk].x0, sh.sy - pieces[pk].y0, sh.t, sh.exc));
                    }
                }

                foreach (var pk in picked)
                {
                    pieces.Add((pk.x0, pk.y0, pk.w, pk.h));
                    tex.Add((pk.ax, pk.ay));
                    masks.Add(0);
                }

                if (p.fixedPieces != null)
                    for (int i = 0; i < p.fixedPieces.Length; i++)
                    {
                        var fp = p.fixedPieces[i];
                        double d = p.fixedScale == null ? 1 : p.fixedScale[i];
                        pieces.Add((fp.x, fp.y, fp.width, fp.height));
                        tex.Add((Texels(fp.width, d, fb), Texels(fp.height, d, fb)));
                        masks.Add(0);
                    }

                // 使い回す色違い特有のブロック: 絵ごとに 1 つ入れ、描く場所の四角形はあとで足す
                int unitAt = pieces.Count, unitCount = p.units?.slots.Count ?? 0;
                for (int i = 0; i < unitCount; i++)
                {
                    var r = p.units.slots[i].r;
                    double d = p.units.scale == null ? 1 : p.units.scale[i];
                    pieces.Add((r.x, r.y, r.width, r.height));
                    tex.Add((Texels(r.width, d, fb), Texels(r.height, d, fb)));
                    masks.Add((int)p.units.places.First(q => q.slot == i && q.turn == 0 && q.rect.Equals(r)).mask);
                }

                // ---- 詰める: 区間のアトラスでの大きさ + のりしろ 2 を圧縮のブロックの倍数にした四角形を、MaxRects (一番下・左に置く) で
                // 詰める。幅は全体の面積から正方形に近いものをいくつか試し、一番小さくなるもの
                var cells = Enumerable.Range(0, pieces.Count).Select(i => (w: CellSize(tex[i].ax, fb), h: CellSize(tex[i].ay, fb))).ToList();
                long area = cells.Sum(c => (long)c.w * c.h);
                int maxW = cells.Count > 0 ? cells.Max(c => c.w) : fb;
                int aw = fb, atlasH = 0;
                var posX = new int[pieces.Count];
                var posY = new int[pieces.Count];
                {
                    long bestArea = long.MaxValue;
                    var tx = new int[pieces.Count];
                    var ty = new int[pieces.Count];
                    // 縦長の大きな区間があると、正方形に近い幅では横が大きく余る (512 × 1136 の 1 枚が 776 × 1144 になる) ので、一番広い区間の幅も試す
                    var widths = new[] { 0, 0.7, 0.85, 1.0, 1.1, 1.25, 1.45, 1.75 }
                        .Select(f => Math.Max(maxW, (int)Math.Ceiling(Math.Sqrt(Math.Max(1, area)) * f / fb) * fb)).Distinct().ToList();
                    // 区間が少なければ、間の幅も全部試す (大きな区間が並ぶと、数ブロックの違いで余りが大きく変わる)
                    if (FineWidths && cells.Count <= 150)
                        for (int bw = maxW; bw <= Math.Max(maxW, Math.Sqrt(area) * 1.8); bw += fb)
                            if (!widths.Contains(bw)) widths.Add(bw);
                    foreach (int bw in widths)
                        for (int order = 0; order < 2; order++)
                        {
                            int bh = PackMaxRects(cells, bw, order, tx, ty);
                            if (bh < 0) continue;
                            long ar = (long)bw * bh;
                            if (ar < bestArea || (ar == bestArea && bw + bh < aw + atlasH))
                            {
                                bestArea = ar;
                                aw = bw;
                                atlasH = bh;
                                Array.Copy(tx, posX, tx.Length);
                                Array.Copy(ty, posY, ty.Length);
                            }
                        }
                }

                var rects = new int[(pieces.Count + dupRects.Count + shrinkDups.Count + edgeDups.Count) * Stride];
                var rectMasks = new int[pieces.Count + dupRects.Count + shrinkDups.Count + edgeDups.Count];
                for (int i = 0; i < pieces.Count; i++)
                {
                    var pc = pieces[i];
                    int o = i * Stride;
                    rects[o] = pc.x0;
                    rects[o + 1] = pc.y0;
                    rects[o + 2] = pc.w;
                    rects[o + 3] = pc.h;
                    rects[o + 4] = posX[i] + PadHalf;
                    rects[o + 5] = posY[i] + PadHalf;
                    rects[o + 6] = SizeBits(tex[i].ax, tex[i].ay, pc.w, pc.h);
                    rectMasks[i] = masks[i];
                }

                // 共有するブロック: 元のアトラスでの位置を指す
                for (int d = 0; d < dupRects.Count; d++)
                {
                    var dr = dupRects[d];
                    int o = (pieces.Count + d) * Stride;
                    rects[o] = dr.x0;
                    rects[o + 1] = dr.y0;
                    rects[o + 2] = dr.w;
                    rects[o + 3] = B;
                    int sax = tex[dr.pi].ax, spw = pieces[dr.pi].w, say = tex[dr.pi].ay, sph = pieces[dr.pi].h;
                    rects[o + 4] = rects[dr.pi * Stride + 4] + (int)((long)dr.ox * sax / spw);
                    rects[o + 5] = rects[dr.pi * Stride + 5] + (int)((long)dr.oy * say / sph);
                    // 元が拡大した区間なら、共有するブロックも同じ倍率のテクセルを指す (元の向きでの大きさ)
                    rects[o + 6] = (dr.t & 7) | ReuseFlag | ((dr.t & RegionShare) != 0 ? RegionFlag : 0) |
                                   SizeBits((int)((long)dr.w * sax / spw), (int)((long)B * say / sph), dr.w, B);
                    rectMasks[pieces.Count + d] = dr.exc == 0 ? 0 : ((1 << KK) - 1) & ~dr.exc;
                }

                // 縮小した区間の共有: 元の区間 (縮小したテクセル) を反転して指す
                for (int d = 0; d < shrinkDups.Count; d++)
                {
                    var sd = shrinkDups[d];
                    int pi = pieces.FindIndex(q => q.x0 == sd.src.x0 && q.y0 == sd.src.y0 && q.w == sd.w && q.h == sd.h);
                    if (pi < 0) throw new InvalidOperationException("shrunk share source is missing from the atlas");
                    int o = (pieces.Count + dupRects.Count + d) * Stride;
                    rects[o] = sd.x0;
                    rects[o + 1] = sd.y0;
                    rects[o + 2] = sd.w;
                    rects[o + 3] = sd.h;
                    rects[o + 4] = rects[pi * Stride + 4];
                    rects[o + 5] = rects[pi * Stride + 5];
                    rects[o + 6] = sd.t | ReuseFlag | SizeBits(tex[pi].ax, tex[pi].ay, sd.w, sd.h);
                }

                // 区間の端の共有: 対称な位置の区間 (等倍) の中を反転して指す
                for (int d = 0; d < edgeDups.Count; d++)
                {
                    var ed = edgeDups[d];
                    int pi = -1;
                    for (int q = 0; q < pieces.Count && pi < 0; q++)
                        if (masks[q] == 0 && WideScaleOk(q, ed.sx - pieces[q].x0, ed.y0 - pieces[q].y0, ed.w, ed.h) && ed.y0 >= pieces[q].y0 && ed.y0 + ed.h <= pieces[q].y0 + pieces[q].h &&
                            ed.sx >= pieces[q].x0 && ed.sx + ed.w <= pieces[q].x0 + pieces[q].w)
                            pi = q;
                    if (pi < 0) throw new InvalidOperationException("edge share source is missing from the atlas");
                    int o = (pieces.Count + dupRects.Count + shrinkDups.Count + d) * Stride;
                    rects[o] = ed.x0;
                    rects[o + 1] = ed.y0;
                    rects[o + 2] = ed.w;
                    rects[o + 3] = ed.h;
                    int TexX(int v) => (int)((long)v * tex[pi].ax / pieces[pi].w);
                    int TexY(int v) => (int)((long)v * tex[pi].ay / pieces[pi].h);
                    rects[o + 4] = rects[pi * Stride + 4] + TexX(ed.sx - pieces[pi].x0);
                    rects[o + 5] = rects[pi * Stride + 5] + TexY(ed.y0 - pieces[pi].y0);
                    rects[o + 6] = 4 | ReuseFlag | (d >= wideAt ? RegionFlag : 0) | SizeBits(TexX(ed.w), TexY(ed.h), ed.w, ed.h);
                }

                // 使い回す絵を最後に並べる (共通のブロックの上に重ねて描くため)。同じ絵の 2 か所目からは、アトラスの同じ場所を指す
                int unitFrom = rectMasks.Length - unitCount;
                if (unitCount > 0)
                {
                    var order = Enumerable.Range(0, rectMasks.Length).Where(i => i < unitAt || i >= unitAt + unitCount).Concat(Enumerable.Range(unitAt, unitCount)).ToList();
                    var more = p.units.places.Where(q => q.turn != 0 || !q.rect.Equals(p.units.slots[q.slot].r)).ToList();
                    var rects0 = rects;
                    rects = new int[(order.Count + more.Count) * Stride];
                    for (int i = 0; i < order.Count; i++) Array.Copy(rects0, order[i] * Stride, rects, i * Stride, Stride);
                    for (int i = 0; i < more.Count; i++)
                    {
                        var q = more[i];
                        int o = (order.Count + i) * Stride, s = (unitFrom + q.slot) * Stride;
                        (rects[o], rects[o + 1], rects[o + 2], rects[o + 3]) = (q.rect.x, q.rect.y, q.rect.width, q.rect.height);
                        (rects[o + 4], rects[o + 5]) = (rects[s + 4], rects[s + 5]);
                        rects[o + 6] = (rects[s + 6] & SizeMask) | q.turn | ReuseFlag;
                    }

                    rectMasks = order.Select(i => rectMasks[i]).Concat(more.Select(q => (int)q.mask)).ToArray();
                }

                var lay = new DiceLayout
                {
                    units = p.units, unitFrom = unitCount > 0 ? unitFrom : int.MaxValue,
                    block = block, atlasWidth = aw, atlasHeight = Math.Max(1, atlasH), workWidth = w, workHeight = h, rects = rects, Reused = dupRects.Count + shrinkDups.Count + edgeDups.Count,
                    ShrunkShared = shrinkDups.Count,
                    MagnifiedShared = dupRects.Count(dr => tex[dr.pi].ax > pieces[dr.pi].w || tex[dr.pi].ay > pieces[dr.pi].h),
                    ShiftedShared = shiftedShares,
                    RegionShared = dupRects.Where(dr => (dr.t & RegionShare) != 0).Sum(dr => dr.w / B),
                    DroppedShares = droppedShares,
                    Shrunk = Enumerable.Range(0, pieces.Count).Count(i => (long)tex[i].ax * tex[i].ay < (long)pieces[i].w * pieces[i].h),
                    Magnified = Enumerable.Range(0, pieces.Count).Count(i => (long)tex[i].ax * tex[i].ay > (long)pieces[i].w * pieces[i].h),
                    masks = rectMasks.Any(m => m != 0) ? rectMasks.Select(m => (long)m).ToArray() : null,
                    variantCount = work.Length,
                    gridX = gx, gridY = gy,
                    PackFill = (float)(area / Math.Max(1.0, (double)aw * Math.Max(1, atlasH))),
                };
                lay.MadeWith = p;
                lay.Init();
                return lay;
            }

            /// <summary>区間の並び (rects。Stride ごと) から作る (外部の並べ方用)。</summary>
            public static DiceLayout FromRects(int block, int atlasWidth, int atlasHeight, int workWidth, int workHeight, int[] rects, long[] masks, int variantCount,
                int gridX = 0, int gridY = 0)
            {
                var d = new DiceLayout
                {
                    block = block, atlasWidth = atlasWidth, atlasHeight = atlasHeight, workWidth = workWidth, workHeight = workHeight, rects = rects,
                    masks = masks, variantCount = variantCount, gridX = gridX, gridY = gridY,
                };
                d.Reused = Enumerable.Range(0, d.Count).Count(r => (d.rects[r * Stride + 6] & ReuseFlag) != 0);
                d.Shrunk = Enumerable.Range(0, d.Count).Count(r => (d.rects[r * Stride + 6] & ReuseFlag) == 0 && AreaRatio(d.rects, r) < 1);
                d.Magnified = Enumerable.Range(0, d.Count).Count(r => (d.rects[r * Stride + 6] & ReuseFlag) == 0 && AreaRatio(d.rects, r) > 1);
                long used = 0;
                for (int r = 0; r < d.Count; r++)
                    if ((d.rects[r * Stride + 6] & ReuseFlag) == 0)
                        used += (long)CellSize(TexW(d.rects[r * Stride + 6], d.rects[r * Stride + 2]), 1) * CellSize(TexH(d.rects[r * Stride + 6], d.rects[r * Stride + 3]), 1);
                d.PackFill = (float)(used / Math.Max(1.0, (double)atlasWidth * atlasHeight));
                d.Init();
                return d;
            }

            public static DiceLayout FromData(SvcSetData data)
            {
                if (data == null || !data.IsDiced) return null;
                var d = new DiceLayout
                {
                    block = data.diceBlock, atlasWidth = data.indexWidth, atlasHeight = data.indexHeight,
                    workWidth = data.report.indexRect.width, workHeight = data.report.indexRect.height, rects = data.diceRects,
                    masks = data.diceMasks, variantCount = data.VariantCount, baseBit = data.IsShared ? data.sharedBase : -1, clips = data.diceClips != null && data.diceClips.Length > 0 ? data.diceClips : null,
                    bilinear = data.diceBilinear != null && data.diceBilinear.Length > 0 ? data.diceBilinear : null,
                };
                d.Reused = Enumerable.Range(0, d.Count).Count(r => (d.rects[r * Stride + 6] & ReuseFlag) != 0);
                d.Shrunk = Enumerable.Range(0, d.Count).Count(r => AreaRatio(d.rects, r) < 1);
                d.Magnified = Enumerable.Range(0, d.Count).Count(r => AreaRatio(d.rects, r) > 1);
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
                    int tw = TexW(rects[o + 6], w), th = TexH(rects[o + 6], h);
                    long mask = MaskOf(r);
                    // 専用のブロックは、描く色違いごとの表に入れる (共通の表はそれ以外の色違いが使う)。カラーパレットで何枚かの色違いが使い回す
                    // 専用のブロックは、共通のブロックがもう入っている画素だけ色違いごとの表に入れる (共通のブロックが先に並ぶ)
                    bool own = mask != 0 && (baseBit >= 0 ? (mask >> baseBit & 1) == 0 : (mask & (mask - 1)) == 0);
                    var users = mask == 0 || baseBit >= 0 && !own ? null : Enumerable.Range(0, 63).Where(k => (mask >> k & 1) != 0).ToArray();

                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            if (clips != null)
                            {
                                int c = r * 4, wx = x0 + x - clips[c], wy = y0 + y - clips[c + 1];
                                if (wx < 0 || wy < 0 || wx >= clips[c + 2] || wy >= clips[c + 3]) continue;
                            }

                            // 画素の中心が入るテクセル
                            int px0 = x, py0 = y;
                            if (t != 0) Xf(t, w, h, x, y, out px0, out py0);
                            int sx = tw == w ? px0 : (int)((px0 + 0.5) * tw / w), sy = th == h ? py0 : (int)((py0 + 0.5) * th / h);
                            int at = (y0 + y) * workWidth + x0 + x, texel = (ay + sy) * atlasWidth + ax + sx;
                            if (own || users != null && _rectOf[at] >= 0)
                                foreach (int k in users)
                                {
                                    AltOf(k);
                                    _altMap[k][at] = texel;
                                    _altRect[k][at] = r;
                                }
                            else
                            {
                                _map[at] = texel;
                                _rectOf[at] = r;
                            }
                        }

                    if ((rects[o + 6] & ReuseFlag) != 0) continue; // 共有: アトラスの場所は元のブロックのもの
                    // のりしろも含めて、どの区間のものか
                    int ph = PadHalf;
                    for (int y = -ph; y < th + ph; y++)
                        for (int x = -ph; x < tw + ph; x++)
                        {
                            int px = ax + x, py = ay + y;
                            if (px < 0 || py < 0 || px >= atlasWidth || py >= atlasHeight) continue;
                            _back[py * atlasWidth + px] = r;
                        }
                }
            }

            int[][] _altMap, _altRect; // 色違いごとのブロック: 色違い k 専用の表 (null = なし)

            /// <summary>色違い k 専用の表を用意する。</summary>
            void AltOf(int k)
            {
                if (_altMap == null || _altMap.Length <= k)
                {
                    Array.Resize(ref _altMap, Math.Max(variantCount, k + 1));
                    Array.Resize(ref _altRect, _altMap.Length);
                }

                if (_altMap[k] != null) return;
                _altMap[k] = Enumerable.Repeat(-1, workWidth * workHeight).ToArray();
                _altRect[k] = Enumerable.Repeat(-1, workWidth * workHeight).ToArray();
            }

            /// <summary>作業用の画像の画素を描く区間 (-1 = 描かない)。variant を指定すると、その色違い専用のブロックがあればそちら。</summary>
            public int RectOf(int x, int y, int variant = 0)
            {
                int i = y * workWidth + x;
                return _altRect != null && variant >= 0 && variant < _altRect.Length && _altRect[variant] != null && _altRect[variant][i] >= 0
                    ? _altRect[variant][i] : Hidden(i, variant) ? -1 : _rectOf[i];
            }

            /// <summary>この色違いでは描かない所か: カラーシフトで透ける専用のブロックの下になる基準の絵、何枚かの色違いだけが重ねる絵で下に何も無い所。</summary>
            bool Hidden(int i, int variant) => variant >= 0 && _rectOf[i] >= 0 && !InMask(MaskOf(_rectOf[i]), variant);

            /// <summary>作業用の画像の画素 → アトラスの画素 (-1 = 描かない)。variant を指定すると、その色違い専用のブロックがあればそちら。</summary>
            public int WorkToAtlas(int x, int y, int variant = 0)
            {
                int i = y * workWidth + x;
                if (_altMap != null && variant >= 0 && variant < _altMap.Length && _altMap[variant] != null && _altMap[variant][i] >= 0) return _altMap[variant][i];
                return Hidden(i, variant) ? -1 : _map[i];
            }

            /// <summary>作業用の画像の画素の中心が、色違い variant ではアトラスのどこ (連続座標) に来るか。描かないなら false。</summary>
            public bool WorkToAtlasPos(int x, int y, out Vector2 pos, int variant = 0)
            {
                int i = y * workWidth + x;
                int r = _altRect != null && variant >= 0 && variant < _altRect.Length && _altRect[variant] != null && _altRect[variant][i] >= 0
                    ? _altRect[variant][i] : Hidden(i, variant) ? -1 : _rectOf[i];
                pos = r < 0 ? default : AtlasPoint(rects, r, x + 0.5f, y + 0.5f);
                return r >= 0;
            }

            /// <summary>
            /// 線対称の許容度で共有したブロックの画素なら、共有元 (描かれる色を持つ画素) の作業用の画像の座標。そうでなければ false。
            /// 画質はこの画素の代わりに共有元の画素で測る (共有元の画質を流用する)。
            /// </summary>
            public bool RegionSourceOf(int x, int y, int variant, out int sx, out int sy)
            {
                sx = sy = -1;
                int r = RectOf(x, y, variant);
                if (r < 0 || (rects[r * Stride + 6] & RegionFlag) == 0) return false;
                int t = WorkToAtlas(x, y, variant);
                if (t < 0) return false;
                AtlasToWork(t % atlasWidth, t / atlasWidth, out sx, out sy);
                return sx >= 0 && sy >= 0 && sx < workWidth && sy < workHeight;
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
                int dx = ax - rects[o + 4], dy = ay - rects[o + 5];
                int rw = rects[o + 2], rh = rects[o + 3], tw = TexW(rects[o + 6], rw), th = TexH(rects[o + 6], rh);
                // 大きさを変えた区間は、テクセルの中心にある画素 (のりしろはとなりの画素)
                if (tw != rw) dx = dx == -1 ? -1 : dx == tw ? rw : (int)Math.Floor((dx + 0.5) * rw / tw);
                if (th != rh) dy = dy == -1 ? -1 : dy == th ? rh : (int)Math.Floor((dy + 0.5) * rh / th);

                x = Math.Min(Math.Max(rects[o] + dx, 0), workWidth - 1);
                y = Math.Min(Math.Max(rects[o + 1] + dy, 0), workHeight - 1);
            }

            /// <summary>
            /// 作業用の画像 (色違いごと) をアトラスに並べる。大きさを変えた区間は、シェーダーと同じバイリニアで描いたときに
            /// 画素の中心が元に近くなるテクセル (最小二乗) にする。seamBlend &gt; 0 なら、解像度が違う区間の境目で高い解像度の側を
            /// となりの解像度に合わせてなめらかにぼかす (0〜1。ぼかす幅 = seamBlend × ブロックの大きさ)。
            /// </summary>
            /// <summary>
            /// 共有したブロックとのつなぎ目をなじませる: 共有したブロックは元の絵の代わりに共有元の絵で描かれるので、
            /// となりの共有しないブロックとの境で色がずれることがある。共有したブロックの「描かれる色 − 元の色」を
            /// ぼかして (幅 約 8 画素)、共有しないブロックの色に足す (境で約半分、離れるほど 0)。不透明度は変えない。
            /// </summary>
            /// <summary>
            /// 共有したブロックとのつなぎ目を、面に沿ってなじませる (オリジナル維持度が 100 未満): 共有したブロックの「描かれる色 − 元の色」を、
            /// 共有しないとなりのブロックへ 1 画素ずつ伝えて足す。伝えるのは色の近い画素どうしの間だけ (となりとの差が大きいほど弱く)
            /// なので、線・色の境目を越えて滲まない。radius 画素で 0 になるよう弱める。不透明度は変えない。
            /// </summary>
            public Color32[][] FeatherShareSeamsAlongSurfaces(Color32[][] work, int w, int h, int radius)
            {
                var res = new Color32[work.Length][];
                for (int k = 0; k < work.Length; k++)
                {
                    var src = work[k];
                    var delta = new float[w * h * 3];
                    var step = new int[w * h]; // 0 = 共有したブロック (伝える元)、1〜radius = 伝わった距離、-1 = まだ
                    bool any = false;
                    for (int q = 0; q < w * h; q++) step[q] = -1;
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            int r = RectOf(x, y, k);
                            if (r < 0 || (rects[r * Stride + 6] & ReuseFlag) == 0) continue;
                            int q = y * w + x;
                            step[q] = 0;
                            int t = WorkToAtlas(x, y, k);
                            if (t < 0) continue;
                            AtlasToWork(t % atlasWidth, t / atlasWidth, out int sx, out int sy);
                            if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                            var o = src[q];
                            var d = src[sy * w + sx];
                            if (o.a == 0 || d.a == 0) continue;
                            delta[q * 3] = d.r - o.r;
                            delta[q * 3 + 1] = d.g - o.g;
                            delta[q * 3 + 2] = d.b - o.b;
                            any = true;
                        }

                    if (!any)
                    {
                        res[k] = src;
                        continue;
                    }

                    // 色の近さ (0〜1): チャンネルの差の最大が 6 以下で 1、30 以上で 0
                    float Sim(Color32 a, Color32 b)
                    {
                        int m = Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b)));
                        return Mathf.Clamp01((30f - m) / 24f);
                    }

                    var outK = (Color32[])src.Clone();
                    var frontier = new List<int>();
                    for (int q = 0; q < w * h; q++)
                        if (step[q] == 0) frontier.Add(q);
                    int[] nx4 = { 1, -1, 0, 0 }, ny4 = { 0, 0, 1, -1 };
                    for (int s = 1; s <= radius && frontier.Count > 0; s++)
                    {
                        var next = new HashSet<int>();
                        foreach (int q in frontier)
                        {
                            int x = q % w, y = q / w;
                            for (int n = 0; n < 4; n++)
                            {
                                int xx = x + nx4[n], yy = y + ny4[n];
                                if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                                int qq = yy * w + xx;
                                if (step[qq] < 0 && src[qq].a > 0) next.Add(qq);
                            }
                        }

                        var vals = new List<(int q, float r, float g, float b)>();
                        foreach (int qq in next)
                        {
                            int x = qq % w, y = qq / w;
                            float sw = 0, r = 0, g = 0, b = 0;
                            for (int n = 0; n < 4; n++)
                            {
                                int xx = x + nx4[n], yy = y + ny4[n];
                                if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                                int qn = yy * w + xx;
                                if (step[qn] < 0 || step[qn] >= s) continue;
                                float sim = Sim(src[qq], src[qn]);
                                sw += 1;
                                r += delta[qn * 3] * sim;
                                g += delta[qn * 3 + 1] * sim;
                                b += delta[qn * 3 + 2] * sim;
                            }

                            if (sw <= 0) continue;
                            vals.Add((qq, r / sw, g / sw, b / sw));
                        }

                        frontier.Clear();
                        float fall = 1f - s / (float)(radius + 1);
                        foreach (var (qq, r, g, b) in vals)
                        {
                            step[qq] = s;
                            delta[qq * 3] = r;
                            delta[qq * 3 + 1] = g;
                            delta[qq * 3 + 2] = b;
                            frontier.Add(qq);
                            float ar = r * fall, ag = g * fall, ab = b * fall;
                            if (Math.Abs(ar) + Math.Abs(ag) + Math.Abs(ab) < 0.5f) continue;
                            var c = outK[qq];
                            outK[qq] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(c.r + ar), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(c.g + ag), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt(c.b + ab), 0, 255), c.a);
                        }
                    }

                    res[k] = outK;
                }

                return res;
            }

            /// <summary>色違い k の、作業用の画像の画素の記録のしかた: 0 = どの区間にも入らない、1 = 等倍以上、2 = 縮小 (縦か横)。</summary>
            internal int RecordKind(int x, int y, int k)
            {
                int r = RectOf(x, y, k);
                if (r < 0) return 0;
                int o = r * Stride, t = rects[o + 6];
                return TexW(t, rects[o + 2]) < rects[o + 2] || TexH(t, rects[o + 3]) < rects[o + 3] ? 2 : 1;
            }

            bool Covers(int k, int x0, int y0, int rw, int rh)
            {
                for (int y = Math.Max(0, y0 - 1); y < Math.Min(workHeight, y0 + rh + 1); y++)
                    for (int x = Math.Max(0, x0 - 1); x < Math.Min(workWidth, x0 + rw + 1); x++)
                        if (units.cover[k][y * workWidth + x]) return true;
                return false;
            }

            /// <summary>使い回す絵を重ねるとき: アトラスの画素を、色違いごとに実際に読むか (描く画素のテクセルと、そのまわり 1 つ)。</summary>
            internal float[] CareMap(int K)
            {
                var care = new float[atlasWidth * atlasHeight * K];
                System.Threading.Tasks.Parallel.For(0, K, k =>
                {
                    for (int y = 0; y < workHeight; y++)
                        for (int x = 0; x < workWidth; x++)
                        {
                            int t = WorkToAtlas(x, y, k);
                            if (t < 0) continue;
                            int ax = t % atlasWidth, ay = t / atlasWidth, r = _back[t];
                            for (int j = Math.Max(0, ay - 1); j <= Math.Min(atlasHeight - 1, ay + 1); j++)
                                for (int i = Math.Max(0, ax - 1); i <= Math.Min(atlasWidth - 1, ax + 1); i++)
                                    if (_back[j * atlasWidth + i] == r) care[(j * atlasWidth + i) * K + k] = 1;
                        }
                });
                return care;
            }

            public Color32[][] ToAtlas(Color32[][] work, int w, int h, float seamBlend = 0, float seamDeltaE = 3f, Color32[][] original = null)
            {
                float[][] pm = null;
                bool anyResized = false;
                for (int r = 0; r < Count && !anyResized; r++) anyResized = Resized(rects[r * Stride + 6]) && (rects[r * Stride + 6] & ReuseFlag) == 0;
                if (anyResized) pm = Premultiplied(work, w, h);
                var src = work;
                if (anyResized && seamBlend > 0)
                {
                    var blended = BlendSeams(pm, w, h, seamBlend, Math.Max(1f, seamDeltaE));
                    if (blended != null)
                    {
                        // 変わった画素だけ色にもどす (変わらない所は元の値のまま)
                        src = new Color32[work.Length][];
                        for (int k = 0; k < work.Length; k++)
                        {
                            src[k] = (Color32[])work[k].Clone();
                            var a = pm[k];
                            var b = blended[k];
                            for (int i = 0; i < w * h; i++)
                            {
                                int q = i * 4;
                                if (a[q] == b[q] && a[q + 1] == b[q + 1] && a[q + 2] == b[q + 2] && a[q + 3] == b[q + 3]) continue;
                                src[k][i] = FromPremultiplied(b, q);
                            }
                        }

                        pm = blended;
                    }
                }

                // 縮小した区間のテクセルのもと: 縮小してよいか調べたのと同じ、見分けにくいノイズを除いた絵。
                // つなぎ目をなじませて区間の端の数画素だけ色が変わると、縮小のテクセルでは表せず、その色が何画素分にも引き伸ばされて、
                // 単色の所に線が入る。そうなる区間は、なじませる前の絵 (original) から作る
                float[][] shrinkPm = null, plainPm = null;
                if (anyResized)
                {
                    shrinkPm = PointMagnify ? pm : ShrinkView(pm, w, h, seamDeltaE);
                    var before = original ?? work;
                    if (before != src)
                    {
                        plainPm = Premultiplied(before, w, h);
                        if (!PointMagnify) plainPm = ShrinkView(plainPm, w, h, seamDeltaE);
                    }
                }

                float[][] ShrinkSource(int r, long mask, int nx, int ny)
                {
                    if (plainPm == null) return shrinkPm;
                    int o = r * Stride, x0 = rects[o], y0 = rects[o + 1], rw = rects[o + 2], rh = rects[o + 3];
                    float Err(float[][] f) => CrossFitMax(f.Where((_, k) => InMask(mask, k)).ToArray(), w, h, x0, y0, x0, y0, rw, rh, nx, ny, 0, float.MaxValue);
                    float after = Err(shrinkPm);
                    return after <= seamDeltaE || after <= Err(plainPm) ? shrinkPm : plainPm;
                }

                var res = new Color32[work.Length][];
                for (int k = 0; k < work.Length; k++) res[k] = new Color32[atlasWidth * atlasHeight];
                System.Threading.Tasks.Parallel.For(0, atlasHeight, ay =>
                {
                    for (int ax = 0; ax < atlasWidth; ax++)
                    {
                        AtlasToWork(ax, ay, out int x, out int y);
                        if (x < 0 || y < 0 || x >= w || y >= h) continue;
                        int u = units == null ? -1 : _back[ay * atlasWidth + ax] - unitFrom;
                        for (int k = 0; k < res.Length; k++) res[k][ay * atlasWidth + ax] = (u >= 0 ? units.drawn[units.slots[u].k] : src[k])[y * w + x];
                    }
                });

                // 大きさを変えた区間: 最小二乗のテクセル (のりしろも。CrossFitMax と同じ計算)
                if (!anyResized) return res;

                float[][] unitPm = null;
                if (units?.scale != null) unitPm = Premultiplied(units.drawn, w, h);
                var fade = PointMagnify || seamBlend <= 0 || !BlendMagnified ? null : CoarseFade.Create(this, pm, w, h, seamBlend);
                System.Threading.Tasks.Parallel.For(0, Count, r =>
                {
                    int o = r * Stride;
                    int tt = rects[o + 6];
                    if (!Resized(tt) || (tt & ReuseFlag) != 0) return;
                    int rw = rects[o + 2], rh = rects[o + 3];
                    int nx = TexW(tt, rw), ny = TexH(tt, rh);
                    var axX = FitAxis.Get(rw, nx);
                    var axY = FitAxis.Get(rh, ny);
                    int tw = nx + 2;
                    long mask = MaskOf(r);
                    // 拡大した区間 (縦・横とも 1 倍か 2 倍) は、エッジを保つ補間で作る
                    bool mag = nx >= rw && ny >= rh && (nx > rw || ny > rh);
                    bool mag2 = mag && (nx == 2 * rw || nx == rw) && (ny == 2 * rh || ny == rh);
                    float[][] texs;
                    if (r >= unitFrom)
                    {
                        // 使い回す絵: 切り出した色違いの絵から作り、使う色違いすべてに入れる
                        int owner = units.slots[r - unitFrom].k;
                        texs = Detail != null ? Detail.Texels(1L << owner, InMask, rects[o], rects[o + 1], rw, rh, nx, ny, PointMagnify)
                            : PointMagnify ? NearestMagnifyTexels(unitPm, 1L << owner, w, h, rects[o], rects[o + 1], rw, rh, nx, ny)
                            : EdgeMagnifyTexels(unitPm, 1L << owner, w, h, rects[o], rects[o + 1], rw, rh, nx, ny);
                        for (int k = 0; k < texs.Length; k++) texs[k] = texs[owner];
                        mask = 0;
                    }
                    else if (mag && Detail != null)
                        texs = Detail.Texels(mask, InMask, rects[o], rects[o + 1], rw, rh, nx, ny, PointMagnify);
                    else if (mag2 && PointMagnify)
                        texs = EpxMagnifyTexels(pm, mask, w, h, rects[o], rects[o + 1], rw, rh, nx, ny);
                    else if (mag && PointMagnify)
                        texs = NearestMagnifyTexels(pm, mask, w, h, rects[o], rects[o + 1], rw, rh, nx, ny);
                    else if (mag && EdgeDirectedMagnify && rects[o] >= 0 && rects[o + 1] >= 0 && rects[o] + rw <= w && rects[o + 1] + rh <= h)
                        texs = EdgeMagnifyTexels(pm, mask, w, h, rects[o], rects[o + 1], rw, rh, nx, ny);
                    else
                    {
                        texs = new float[work.Length][];
                        var from = mag ? pm : ShrinkSource(r, mask, nx, ny);
                        for (int k = 0; k < work.Length; k++)
                            if (InMask(mask, k))
                                texs[k] = FitTexels(from[k], w, h, rects[o], rects[o + 1], axX, axY);
                    }
                    // 重ねる絵の下になる所がある色違い: 元の解像度の絵には重ねる絵が写っているので、埋めた絵から作る
                    if (mag && Detail != null && units != null && r < unitFrom)
                        for (int k = 0; k < work.Length; k++)
                            if (InMask(mask, k) && Covers(k, rects[o], rects[o + 1], rw, rh))
                                texs[k] = FitTexels(pm[k], w, h, rects[o], rects[o + 1], axX, axY);
                    if (mag && fade != null && r < unitFrom) fade.Apply(texs, mask, r, nx, ny);
                    for (int k = 0; k < work.Length; k++)
                    {
                        if (!InMask(mask, k)) continue;
                        var tex = texs[k];
                        for (int j = -1; j <= ny; j++)
                            for (int i = -1; i <= nx; i++)
                            {
                                int px = rects[o + 4] + i, py = rects[o + 5] + j;
                                if (px < 0 || py < 0 || px >= atlasWidth || py >= atlasHeight || _back[py * atlasWidth + px] != r) continue;
                                res[k][py * atlasWidth + px] = FromPremultiplied(tex, ((j + 1) * tw + i + 1) * 4);
                            }
                    }
                });

                return res;
            }

            /// <summary>
            /// 拡大した区間のテクセルを、自分より粗い区間に近いほど、となりと同じ粗さの絵 (拡大する前の作業用の画像を、描くときと同じ補間で引き伸ばしたもの) に
            /// 近づける (境目で 1、離れるほど 0)。くっきりした所からぼけた所へ急に変わる線が見えないようにする。
            /// 重みは区間ごとではなく、一番近い粗い画素までの距離で決める (拡大した区間どうしの境目に、新しい段差を作らないため)。
            /// </summary>
            sealed class CoarseFade
            {
                DiceLayout lay;
                float[][] coarse; // 引き伸ばした絵
                int w, h, cw, ch;
                readonly Dictionary<(int, int), float[]> weights = new(); // 解像度 (横, 縦) ごとの、画素の重み

                static (int, int) Key((double x, double y) d) => ((int)Math.Round(d.x * 64), (int)Math.Round(d.y * 64));

                internal static CoarseFade Create(DiceLayout lay, float[][] pm, int w, int h, float strength)
                {
                    int count = lay.Count;
                    var key = new (int x, int y)[count];
                    var fine = new HashSet<(int, int)>();
                    for (int r = 0; r < count; r++)
                    {
                        key[r] = Key(lay.DensityOf(r));
                        if ((lay.rects[r * Stride + 6] & ReuseFlag) == 0 && key[r].x >= 64 && key[r].y >= 64 && (key[r].x > 64 || key[r].y > 64)) fine.Add(key[r]);
                    }

                    if (fine.Count == 0) return null;
                    var f = new CoarseFade { lay = lay, w = w, h = h, cw = w, ch = h, coarse = pm };
                    float len = Math.Max(1f, strength * lay.block * 0.5f);
                    foreach (var k in fine) f.weights[k] = f.Weights(key, k, len);
                    if (lay.Detail != null)
                    {
                        f.cw = Math.Max(w, (int)Math.Round(w * lay.Detail.sx));
                        f.ch = Math.Max(h, (int)Math.Round(h * lay.Detail.sy));
                        f.coarse = new float[pm.Length][];
                        System.Threading.Tasks.Parallel.For(0, pm.Length, k => f.coarse[k] = Downscaler.Up(pm[k], w, h, f.cw, f.ch));
                    }

                    return f;
                }

                float[] Weights((int x, int y)[] key, (int x, int y) own, float len)
                {
                    int R = (int)Math.Ceiling(len) + 1, W = w, H = h;
                    var rof = lay._rectOf;
                    int stride = lay.workWidth;
                    // 横に一番近い粗い画素までの距離 → 縦も合わせた距離
                    var dx = new int[W * H];
                    System.Threading.Tasks.Parallel.For(0, H, y =>
                    {
                        int last = -10000;
                        for (int x = 0; x < W; x++)
                        {
                            int r = rof[y * stride + x];
                            if (r >= 0 && (key[r].x < own.x || key[r].y < own.y)) last = x;
                            dx[y * W + x] = x - last;
                        }

                        last = 100000;
                        for (int x = W - 1; x >= 0; x--)
                        {
                            if (dx[y * W + x] == 0) last = x;
                            dx[y * W + x] = Math.Min(dx[y * W + x], last - x);
                        }
                    });
                    var v = new float[W * H];
                    System.Threading.Tasks.Parallel.For(0, H, y =>
                    {
                        for (int x = 0; x < W; x++)
                        {
                            long best = long.MaxValue;
                            for (int yy = Math.Max(0, y - R); yy <= Math.Min(H - 1, y + R); yy++)
                            {
                                long d = dx[yy * W + x];
                                best = Math.Min(best, d * d + (yy - y) * (yy - y));
                            }

                            float t = Mathf.Clamp01(1 - ((float)Math.Sqrt(best) - 0.5f) / len);
                            v[y * W + x] = t * t * (3 - 2 * t);
                        }
                    });
                    return v;
                }

                static void Bilinear(float x, float y, int W, int H, out int a, out int b, out int c, out int d, out float fx, out float fy)
                {
                    x = Mathf.Clamp(x, 0, W - 1);
                    y = Mathf.Clamp(y, 0, H - 1);
                    int xa = (int)x, ya = (int)y, xb = Math.Min(xa + 1, W - 1), yb = Math.Min(ya + 1, H - 1);
                    (fx, fy) = (x - xa, y - ya);
                    (a, b, c, d) = (ya * W + xa, ya * W + xb, yb * W + xa, yb * W + xb);
                }

                internal void Apply(float[][] texs, long mask, int r, int nx, int ny)
                {
                    if (!weights.TryGetValue(Key(lay.DensityOf(r)), out var wt)) return;
                    int o = r * Stride, tw = nx + 2;
                    int[] rc = lay.rects;
                    for (int j = -1; j <= ny; j++)
                        for (int i = -1; i <= nx; i++)
                        {
                            // テクセルの真ん中の位置 (作業用の画像の画素)
                            float px = rc[o] + (i + 0.5f) * rc[o + 2] / nx, py = rc[o + 1] + (j + 0.5f) * rc[o + 3] / ny;
                            Bilinear(px - 0.5f, py - 0.5f, w, h, out int a, out int b, out int c, out int d, out float fx, out float fy);
                            float t = (wt[a] * (1 - fx) + wt[b] * fx) * (1 - fy) + (wt[c] * (1 - fx) + wt[d] * fx) * fy;
                            if (t <= 0) continue;
                            Bilinear(px * cw / w - 0.5f, py * ch / h - 0.5f, cw, ch, out a, out b, out c, out d, out fx, out fy);
                            int q = ((j + 1) * tw + i + 1) * 4;
                            for (int k = 0; k < coarse.Length; k++)
                            {
                                if (!InMask(mask, k)) continue;
                                var s = coarse[k];
                                for (int n = 0; n < 4; n++)
                                {
                                    float v = (s[a * 4 + n] * (1 - fx) + s[b * 4 + n] * fx) * (1 - fy) + (s[c * 4 + n] * (1 - fx) + s[d * 4 + n] * fx) * fy;
                                    texs[k][q + n] += (v - texs[k][q + n]) * t;
                                }
                            }
                        }
                }
            }

            internal static bool BlendMagnified = true;

            /// <summary>縦横 (2r+1) の平均でぼかす (乗算済み RGBA。画像の外は透明 = 0)。</summary>
            internal static float[] BoxBlur(float[] src, int w, int h, int r) => ViewBurst.BoxBlur(src, w, h, r);

            static Color32 FromPremultiplied(float[] f, int q)
            {
                float a = f[q + 3];
                if (a <= 0) return default;
                return new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(f[q] / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(f[q + 1] / a * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(f[q + 2] / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255));
            }

            /// <summary>区間 r の解像度 (横, 縦。テクセル / 画素。共有は元の区間と同じ 1)。</summary>
            (double x, double y) DensityOf(int r)
            {
                int o = r * Stride;
                return ((double)TexW(rects[o + 6], rects[o + 2]) / rects[o + 2], (double)TexH(rects[o + 6], rects[o + 3]) / rects[o + 3]);
            }

            /// <summary>
            /// 解像度が違う区間の境目をなめらかにつなぐ: 境目から strength × ブロックの大きさ (ただし、となりのテクセル 1 つ分の幅まで) の所までの、
            /// 解像度が高い側の画素の色を、となりの区間のテクセルの幅 (境目からの距離の 2 倍 + 1 まで) の平均 (ぼかし) に近づける
            /// (境目で 1、離れるほど 0 へ。不透明度は変えない)。
            /// ぼかすのに使うのは、その画素と色の近い画素だけ (どの色違いでも ΔE が tolDE の 2 倍未満。近いほど重い)。縮小したブロックは単純な所なので、
            /// なじませたいのも単純な面だけ。となりに線・輪郭があるとき、それまで混ぜると線が滲んで薄くなる。
            /// 共有の元・共有するブロックは変えない (同じ絵を別の場所でも使うため)。変える所が無ければ null。
            /// </summary>
            float[][] BlendSeams(float[][] pm, int w, int h, float strength, float tolDE)
            {
                int L = Math.Max(1, (int)Math.Round(strength * block));
                // 共有の元 (共有するブロックがアトラスで指す区間)
                var source = new bool[Count];
                for (int r = 0; r < Count; r++)
                {
                    int o = r * Stride;
                    if ((rects[o + 6] & ReuseFlag) == 0) continue;
                    int s = _back[rects[o + 5] * atlasWidth + rects[o + 4]];
                    if (s >= 0) source[s] = true;
                }

                // 画素ごと: ぼかしの大きさ (横, 縦の画素数) と重み。重みが大きい境目を使う
                var weight = new float[w * h];
                var kx = new int[w * h];
                var ky = new int[w * h];
                bool any = false;
                for (int r = 0; r < Count; r++)
                {
                    int o = r * Stride;
                    if ((rects[o + 6] & ReuseFlag) != 0 || source[r] || MaskOf(r) != 0) continue;
                    int x0 = rects[o], y0 = rects[o + 1], rw = rects[o + 2], rh = rects[o + 3];
                    var (dx, dy) = DensityOf(r);
                    // となりの画素 (区間の外側) の区間の解像度が自分より低ければ、そのテクセルの幅でぼかす
                    void Side(int nxp, int nyp, int dist, int x, int y)
                    {
                        if (nxp < 0 || nyp < 0 || nxp >= w || nyp >= h || dist >= L) return;
                        int nr = _rectOf[nyp * workWidth + nxp];
                        if (nr < 0) return;
                        var (ex, ey) = (rects[nr * Stride + 6] & ReuseFlag) != 0 ? (1.0, 1.0) : DensityOf(nr);
                        int bx = ex < Math.Min(1, dx) - 1e-6 ? (int)Math.Round(1 / ex) : 1;
                        int by = ey < Math.Min(1, dy) - 1e-6 ? (int)Math.Round(1 / ey) : 1;
                        if (bx <= 1 && by <= 1) return;
                        // なじませるのは、となりのテクセル 1 つ分の幅まで (強く縮小した区間のとなりでも、ブロック全体や
                        // 拡大記録した細部を滲ませない)。ぼかしの幅も、境目からの距離の 2 倍 + 1 まで
                        int lr = Math.Min(L, Math.Max(bx, by));
                        if (dist >= lr) return;
                        int cap = 2 * (lr - dist) + 1;
                        bx = Math.Min(bx, cap);
                        by = Math.Min(by, cap);
                        if (bx <= 1 && by <= 1) return;
                        float wt = 1f - dist / (float)lr;
                        int i = y * w + x;
                        if (wt <= weight[i]) return;
                        weight[i] = wt;
                        kx[i] = bx;
                        ky[i] = by;
                        any = true;
                    }

                    for (int y = y0; y < y0 + rh; y++)
                        for (int x = x0; x < x0 + rw; x++)
                        {
                            if (_rectOf[y * workWidth + x] != r) continue;
                            int dl = x - x0, dr = x0 + rw - 1 - x, db = y - y0, dt = y0 + rh - 1 - y;
                            if (Math.Min(Math.Min(dl, dr), Math.Min(db, dt)) >= L) continue;
                            Side(x0 - 1, y, dl, x, y);
                            Side(x0 + rw, y, dr, x, y);
                            Side(x, y0 - 1, db, x, y);
                            Side(x, y0 + rh, dt, x, y);
                        }
                }

                if (!any) return null;
                // 画素ごとに、まわりの色の近い画素だけの平均を作って混ぜる
                int K = pm.Length;
                var res = pm.Select(f => (float[])f.Clone()).ToArray();
                var lab = new float[K][];
                System.Threading.Tasks.Parallel.For(0, K, k => lab[k] = LabPremulImage(pm[k]));
                System.Threading.Tasks.Parallel.For(0, h, y =>
                {
                    var sum = new float[K * 4];
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (weight[i] <= 0) continue;
                        Array.Clear(sum, 0, sum.Length);
                        int rx = kx[i] / 2, ry = ky[i] / 2;
                        float tot = 0;
                        for (int yy = Math.Max(0, y - ry); yy <= Math.Min(h - 1, y + ry); yy++)
                            for (int xx = Math.Max(0, x - rx); xx <= Math.Min(w - 1, x + rx); xx++)
                            {
                                int j = yy * w + xx;
                                float de = 0;
                                for (int k = 0; k < K && de < 2 * tolDE; k++) de = Math.Max(de, LabDE(lab[k], i * 4, lab[k], j * 4));
                                float v = 1f - de / (2 * tolDE);
                                if (v <= 0) continue;
                                tot += v;
                                for (int k = 0; k < K; k++)
                                    for (int c = 0; c < 4; c++) sum[k * 4 + c] += pm[k][j * 4 + c] * v;
                            }

                        if (tot <= 0) continue;
                        for (int k = 0; k < K; k++)
                        {
                            // 不透明度は変えず (輪郭をぼかさない・透明な所に色を出さない)、色だけをぼかした色に近づける
                            float a = pm[k][i * 4 + 3], ba = sum[k * 4 + 3];
                            if (a <= 0 || ba <= 0) continue;
                            for (int c = 0; c < 3; c++)
                            {
                                float col = pm[k][i * 4 + c] / a, bc = Mathf.Clamp01(sum[k * 4 + c] / ba);
                                res[k][i * 4 + c] = (col + (bc - col) * weight[i]) * a;
                            }
                        }
                    }
                });
                return res;
            }

            /// <summary>色違いごとの乗算済み RGBA (0〜1、画素 × 4)。</summary>
            public static float[][] Premultiplied(Color32[][] work, int w, int h)
            {
                var res = new float[work.Length][];
                for (int k = 0; k < work.Length; k++)
                {
                    var f = res[k] = BurstOps.Rent(w * h * 4);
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

            /// <summary>最小二乗の正則化の強さ (テクセルを受け持つ画素の平均に寄せる。のりしろなど画素の中心に効かないテクセルが決まる)。</summary>
            const double FitLambda = 0.02;
            /// <summary>縮小記録のテクセルを求めるときの、ブロックの辺の画素の重み (中の画素 = 1。四隅はその 2 乗) と、重くする幅 (画素)。</summary>
            const float EdgeWeight = 4f;
            const int EdgeWidth = 3;

            /// <summary>
            /// 1 軸: 画素 n をテクセル m (と両側ののりしろ 1 つずつ。添え字 = テクセル + 1) で表すときの、画素 p の中心の
            /// バイリニアの重み (テクセル j0[p] に 1 − f[p]、j0[p] + 1 に f[p]) と、(WᵀW + λI) の三重対角の解き方 (Thomas)。
            /// </summary>
            sealed class FitAxis
            {
                public int n, m;
                public int[] j0;
                public float[] f, wt;
                public int[] lo, hi; // テクセル j (添え字 j + 1) が受け持つ画素の範囲 [lo, hi) (区間の左端から。外は画像の端まで伸ばす)
                public double[] sub, cp, den;

                static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), FitAxis> Cache = new System.Collections.Concurrent.ConcurrentDictionary<(int, int), FitAxis>();
                public static FitAxis Get(int n, int m) => Cache.Count > 4096 ? new FitAxis(n, m) : Cache.GetOrAdd((n, m), key => new FitAxis(key.Item1, key.Item2));

                FitAxis(int n, int m)
                {
                    this.n = n;
                    this.m = m;
                    int N = m + 2;
                    j0 = new int[n];
                    f = new float[n];
                    wt = new float[n];
                    var diag = new double[N];
                    var off = new double[N];
                    double r = (double)m / n;
                    for (int p = 0; p < n; p++)
                    {
                        double a = (p + 0.5) * r - 0.5;
                        int j = (int)Math.Floor(a + 1e-9);
                        double fr = Math.Max(0, a - j);
                        j0[p] = j;
                        f[p] = (float)fr;
                        // となりのブロックと接するキワの画素ほど重くして、境目で色がずれないようにする
                        double g = m < n ? 1 + (EdgeWeight - 1) * Math.Max(0, 1 - Math.Min(p, n - 1 - p) / (double)EdgeWidth) : 1;
                        wt[p] = (float)g;
                        g = wt[p];
                        diag[j + 1] += g * (1 - fr) * (1 - fr);
                        diag[j + 2] += g * fr * fr;
                        off[j + 1] += g * (1 - fr) * fr;
                    }

                    sub = new double[N];
                    cp = new double[N];
                    den = new double[N];
                    for (int k = 0; k < N; k++)
                    {
                        double b = diag[k] + FitLambda;
                        sub[k] = k > 0 ? off[k - 1] : 0;
                        den[k] = k > 0 ? b - sub[k] * cp[k - 1] : b;
                        cp[k] = k < N - 1 ? off[k] / den[k] : 0;
                    }

                    lo = new int[N];
                    hi = new int[N];
                    double s = (double)n / m;
                    for (int k = 0; k < N; k++)
                    {
                        int j = k - 1;
                        lo[k] = (int)Math.Floor(j * s + 1e-6);
                        hi[k] = Math.Max(lo[k] + 1, (int)Math.Ceiling((j + 1) * s - 1e-6));
                    }
                }

                /// <summary>rhs (長さ m + 2) を解く (上書き)。</summary>
                public void Solve(double[] d)
                {
                    int N = m + 2;
                    d[0] /= den[0];
                    for (int k = 1; k < N; k++) d[k] = (d[k] - sub[k] * d[k - 1]) / den[k];
                    for (int k = N - 2; k >= 0; k--) d[k] -= cp[k] * d[k + 1];
                }
            }

            /// <summary>
            /// 範囲 (x0, y0) の画素 ax.n × ay.n を、テクセル ax.m × ay.m と周り 1 つ (乗算済み RGBA。テクセル (i, j) =
            /// [((j + 1) * (m + 2) + i + 1) * 4]) で表す。横、縦の順に、バイリニアで画素の中心が元に近くなる最小二乗で求める。
            /// </summary>
            static float[] FitTexels(float[] f, int w, int h, int x0, int y0, FitAxis axX, FitAxis axY)
            {
                float err = 0;
                return Fit(f, w, h, x0, y0, axX, axY, int.MinValue, 0, 0, 0, ref err, new float[(axX.m + 2) * (axY.m + 2) * 4]);
            }

            /// <summary>FitTexels。dx が int.MinValue でなければ、引き伸ばした結果と (dx, dy) の画素の差の最大 (CrossFitMax) も maxErr に入れる。</summary>
            static unsafe float[] Fit(float[] f, int w, int h, int x0, int y0, FitAxis axX, FitAxis axY, int dx, int dy, int t, float maxLimit, ref float maxErr, float[] tex)
            {
                int NX = axX.m + 2, NY = axY.m + 2;
                int need = ((axY.n + axY.hi[NY - 1] - axY.lo[0]) * NX + Math.Max(NX, NY)) * 4;
                if (s_fitWork == null || s_fitWork.Length < need) s_fitWork = new double[need];
                fixed (float* pf = f, pt = tex, lut = LinLut, xf = axX.f, yf = axY.f, xw = axX.wt, yw = axY.wt)
                fixed (int* xj = axX.j0, xl = axX.lo, xh = axX.hi, yj = axY.j0, yl = axY.lo, yh = axY.hi)
                fixed (double* xs = axX.sub, xc = axX.cp, xd = axX.den, ys = axY.sub, yc = axY.cp, yd = axY.den, wk = s_fitWork)
                {
                    var c = new DiceBurst.FitCtx
                    {
                        ax = new DiceBurst.Axis { n = axX.n, m = axX.m, j0 = xj, lo = xl, hi = xh, f = xf, wt = xw, sub = xs, cp = xc, den = xd },
                        ay = new DiceBurst.Axis { n = axY.n, m = axY.m, j0 = yj, lo = yl, hi = yh, f = yf, wt = yw, sub = ys, cp = yc, den = yd },
                        f = pf, tex = pt, lut = lut, work = wk, w = w, h = h, x0 = x0, y0 = y0, lambda = FitLambda,
                        dx = dx, dy = dy, t = t, maxErr = maxErr, maxLimit = maxLimit, opposite = OppositeColorDeltaE, alphaDE = AlphaDE,
                    };
                    DiceBurst.FitF.Invoke(&c, 0);
                    maxErr = c.maxErr;
                }

                return tex;
            }

            [ThreadStatic] static double[] s_fitWork;
            [ThreadStatic] static float[] s_fitTex; // 誤差だけを調べるとき (CrossFitMax) のテクセルの置き場

            /// <summary>
            /// 拡大記録の区間のテクセルを、エッジを保つ補間 (DCCI: Directional Cubic Convolution Interpolation、Zhou ほか 2012) で作る。
            /// 1. 元の画素の間 (斜めの中点) を、45°・135° の向きの差の和を比べ、なめらかな向き (差が小さい向き) に沿った 3 次補間で埋める
            ///    (はっきりしない所は両方の向きを差の 5 乗の逆数で重み付け)
            /// 2. 残り (縦・横の中点) を、同じように縦・横で埋める
            /// 3. テクセル (画素の ±1/4 の位置) を、この 2 倍の絵の中点の平均で作る
            /// 4. 戻し補正: 画素の中心 (テクセル 2 × 2 の角) にバイリニアで描いた色が元の画素とちょうど同じになるよう、画素ごとの差を
            ///    そのテクセルに足す (等倍の見た目は元の画素と同じで、拡大して見たときに輪郭が階段にならずなめらかになる)
            /// 向きの判定は全部の色違いのまとめ (どのチャンネルの差も足す) で 1 つに決め、全部の色違いで同じ重みを使う
            /// (色違いどうしで同じインデックスに合うように)。補間の行き過ぎは、まわりの元の画素の範囲に収める。
            /// 片方の向きだけ拡大する区間は、その向きだけ 2 倍の絵の値を使う。戻り値は FitTexels と同じ並び (周り 1 つ込み)。
            /// </summary>
            /// <summary>
            /// 拡大記録の区間のテクセルを EPX (Scale2x) 式で作る (補間しない「ポイント」で描くとき)。各画素を 2 × 2 のテクセルに複製し、
            /// 斜めの輪郭の所だけ、角のテクセルをとなりの色にする (角をはさむ 2 つのとなりが同じ色で、その反対側のとなりとは違うとき)。
            /// 等倍で描くとほぼ元の色のまま、拡大して描くと斜めの輪郭の階段が半分の細かさになる。色が同じかは全部の色違いで見る
            /// (色違いどうしで同じインデックスに合うように)。片方の向きだけ拡大する区間は複製だけ。戻り値は FitTexels と同じ並び (周り 1 つ込み)。
            /// </summary>
            static float[][] EpxMagnifyTexels(float[][] pm, long mask, int w, int h, int x0, int y0, int rw, int rh, int nx, int ny)
            {
                int K = pm.Length, TW = nx + 2, TH = ny + 2;
                bool magX = nx == 2 * rw, magY = ny == 2 * rh;
                var ks = Enumerable.Range(0, K).Where(k => InMask(mask, k)).ToArray();
                int Q(int x, int y) => (Math.Min(Math.Max(y, 0), h - 1) * w + Math.Min(Math.Max(x, 0), w - 1)) * 4;
                const float EqTol = 6f / 255f;
                bool Eq(int qa, int qb)
                {
                    foreach (int k in ks)
                        for (int c = 0; c < 4; c++)
                            if (Math.Abs(pm[k][qa + c] - pm[k][qb + c]) > EqTol) return false;
                    return true;
                }

                var res = new float[K][];
                foreach (int k in ks) res[k] = new float[TW * TH * 4];
                for (int v = -1; v <= ny; v++)
                    for (int u = -1; u <= nx; u++)
                    {
                        int px = magX ? (int)Math.Floor(u / 2.0) : u, py = magY ? (int)Math.Floor(v / 2.0) : v;
                        int x = x0 + px, y = y0 + py;
                        int src = Q(x, y);
                        if (magX && magY)
                        {
                            int sx = u - 2 * px, sy = v - 2 * py; // 0 / 1: 角の向き
                            int hN = Q(sx == 0 ? x - 1 : x + 1, y), vN = Q(x, sy == 0 ? y - 1 : y + 1);
                            int hO = Q(sx == 0 ? x + 1 : x - 1, y), vO = Q(x, sy == 0 ? y + 1 : y - 1);
                            if (Eq(hN, vN) && !Eq(hN, vO) && !Eq(vN, hO)) src = vN;
                        }

                        int o = ((v + 1) * TW + u + 1) * 4;
                        foreach (int k in ks)
                            for (int c = 0; c < 4; c++) res[k][o + c] = pm[k][src + c];
                    }

                return res;
            }

            /// <summary>1 倍・2 倍でない拡大の戻し補正の回数。</summary>
            internal static int FracMagnifyCorrect = 4;

            /// <summary>
            /// 最近傍で描く (Point) ときの、1 倍・2 倍でない拡大: テクセルの中心が乗る画素の色 (周り 1 つ込み)。
            /// 最近傍では画素の中心に一番近いテクセルが描かれ、それはその画素の上にあるので、元の絵がそのまま描かれる。
            /// </summary>
            static float[][] NearestMagnifyTexels(float[][] pm, long mask, int w, int h, int x0, int y0, int rw, int rh, int nx, int ny)
            {
                int TW = nx + 2, TH = ny + 2;
                var res = new float[pm.Length][];
                for (int k = 0; k < pm.Length; k++)
                {
                    if (!InMask(mask, k)) continue;
                    var f = pm[k];
                    var tex = res[k] = new float[TW * TH * 4];
                    for (int v = -1; v <= ny; v++)
                    {
                        int py = (int)Math.Floor((v + 0.5) * rh / ny);
                        int sy = Math.Min(Math.Max(y0 + py, 0), h - 1);
                        for (int u = -1; u <= nx; u++)
                        {
                            int px = (int)Math.Floor((u + 0.5) * rw / nx);
                            int sx = Math.Min(Math.Max(x0 + px, 0), w - 1);
                            Array.Copy(f, (sy * w + sx) * 4, tex, ((v + 1) * TW + u + 1) * 4, 4);
                        }
                    }
                }

                return res;
            }

            /// <summary>区間のテクセル (ResolutionPick で試すとき用。ToAtlas と同じ作り方。ただし拡大した絵の手本は使わない)。</summary>
            internal static float[][] TrialTexels(float[][] pm, int w, int h, int x0, int y0, int rw, int rh, int nx, int ny)
            {
                if (nx >= rw && ny >= rh && (nx > rw || ny > rh) && x0 >= 0 && y0 >= 0 && x0 + rw <= w && y0 + rh <= h) return EdgeMagnifyTexels(pm, 0, w, h, x0, y0, rw, rh, nx, ny);
                var axX = FitAxis.Get(rw, nx);
                var axY = FitAxis.Get(rh, ny);
                return pm.Select(f => FitTexels(f, w, h, x0, y0, axX, axY)).ToArray();
            }

            static float[][] EdgeMagnifyTexels(float[][] pm, long mask, int w, int h, int x0, int y0, int rw, int rh, int nx, int ny)
            {
                const int M = 4;
                int K = pm.Length, RW = rw + 2 * M, RH = rh + 2 * M, W2 = 2 * RW - 1, H2 = 2 * RH - 1;
                var ks = Enumerable.Range(0, K).Where(k => InMask(mask, k)).ToArray();
                // 2 倍の絵 (色違いごと、乗算済み RGBA)。[(Y * W2 + X) * 4]
                var I2 = new float[K][];
                foreach (int k in ks)
                {
                    var f = pm[k];
                    var g = I2[k] = new float[W2 * H2 * 4];
                    for (int j = 0; j < RH; j++)
                        for (int i = 0; i < RW; i++)
                        {
                            int sx = Math.Min(Math.Max(x0 - M + i, 0), w - 1), sy = Math.Min(Math.Max(y0 - M + j, 0), h - 1);
                            Array.Copy(f, (sy * w + sx) * 4, g, ((2 * j) * W2 + 2 * i) * 4, 4);
                        }
                }

                float Diff(int a, int b)
                {
                    float s0 = 0;
                    foreach (int k in ks)
                    {
                        var g = I2[k];
                        for (int c = 0; c < 4; c++) s0 += Math.Abs(g[a * 4 + c] - g[b * 4 + c]);
                    }

                    return s0;
                }

                int At(int X, int Y) => Y * W2 + X;
                // 2 つの向きの 3 次補間 (重み −1, 9, 9, −1 / 16) を、差の和で選ぶ・混ぜる。clamp は 4 つの近い元の画素の範囲
                void Fill(int X, int Y, (int, int)[] da, (int, int)[] db, double ga, double gb, (int, int)[] near)
                {
                    double wa, wb;
                    if ((1 + ga) * 1.15 < 1 + gb) { wa = 1; wb = 0; }
                    else if ((1 + gb) * 1.15 < 1 + ga) { wa = 0; wb = 1; }
                    else
                    {
                        wa = 1 / (1 + Math.Pow(ga, 5));
                        wb = 1 / (1 + Math.Pow(gb, 5));
                    }

                    double sw = wa + wb;
                    foreach (int k in ks)
                    {
                        var g = I2[k];
                        for (int c = 0; c < 4; c++)
                        {
                            double va = (-g[At(da[0].Item1, da[0].Item2) * 4 + c] + 9 * g[At(da[1].Item1, da[1].Item2) * 4 + c] + 9 * g[At(da[2].Item1, da[2].Item2) * 4 + c] - g[At(da[3].Item1, da[3].Item2) * 4 + c]) / 16;
                            double vb = (-g[At(db[0].Item1, db[0].Item2) * 4 + c] + 9 * g[At(db[1].Item1, db[1].Item2) * 4 + c] + 9 * g[At(db[2].Item1, db[2].Item2) * 4 + c] - g[At(db[3].Item1, db[3].Item2) * 4 + c]) / 16;
                            double v = (wa * va + wb * vb) / sw;
                            float lo = float.MaxValue, hi = float.MinValue;
                            foreach (var (nxp, nyp) in near)
                            {
                                float e = g[At(nxp, nyp) * 4 + c];
                                lo = Math.Min(lo, e);
                                hi = Math.Max(hi, e);
                            }

                            g[At(X, Y) * 4 + c] = (float)Math.Min(Math.Max(v, lo), hi);
                        }
                    }
                }

                // 1. 斜めの中点 (X, Y とも奇数)。1・2 とも、読むのは前の段までに決まった画素だけなので、行ごとに並列
                System.Threading.Tasks.Parallel.For(0, H2 / 2, row =>
                {
                    int Y = 2 * row + 1;
                    for (int X = 1; X < W2; X += 2)
                    {
                        var near = new[] { (X - 1, Y - 1), (X + 1, Y - 1), (X - 1, Y + 1), (X + 1, Y + 1) };
                        if (X < 3 || Y < 3 || X > W2 - 4 || Y > H2 - 4)
                        {
                            // 端は 4 つの平均
                            foreach (int k in ks)
                                for (int c = 0; c < 4; c++)
                                    I2[k][At(X, Y) * 4 + c] = near.Sum(t => I2[k][At(t.Item1, t.Item2) * 4 + c]) / 4;
                            continue;
                        }

                        double g1 = 0, g2 = 0; // g1: 右上がり (1, 1) の向きの差、g2: 右下がり (1, −1)
                        for (int b = -1; b <= 1; b++)
                            for (int a = -1; a <= 1; a++)
                            {
                                int px = X - 1 + 2 * a, py = Y - 1 + 2 * b;
                                g1 += Diff(At(px, py), At(px + 2, py + 2));
                                g2 += Diff(At(px + 2, py), At(px, py + 2));
                            }

                        Fill(X, Y,
                            new[] { (X - 3, Y - 3), (X - 1, Y - 1), (X + 1, Y + 1), (X + 3, Y + 3) },
                            new[] { (X + 3, Y - 3), (X + 1, Y - 1), (X - 1, Y + 1), (X - 3, Y + 3) }, g1, g2, near);
                    }
                });

                // 2. 縦・横の中点 (X + Y が奇数)
                System.Threading.Tasks.Parallel.For(0, H2, Y =>
                {
                    for (int X = (Y + 1) % 2; X < W2; X += 2)
                    {
                        var near = new[] { (X - 1, Y), (X + 1, Y), (X, Y - 1), (X, Y + 1) }
                            .Where(t => t.Item1 >= 0 && t.Item2 >= 0 && t.Item1 < W2 && t.Item2 < H2).ToArray();
                        if (X < 3 || Y < 3 || X > W2 - 4 || Y > H2 - 4)
                        {
                            foreach (int k in ks)
                                for (int c = 0; c < 4; c++)
                                    I2[k][At(X, Y) * 4 + c] = near.Sum(t => I2[k][At(t.Item1, t.Item2) * 4 + c]) / near.Length;
                            continue;
                        }

                        double gh = Diff(At(X - 3, Y), At(X - 1, Y)) + Diff(At(X - 1, Y), At(X + 1, Y)) + Diff(At(X + 1, Y), At(X + 3, Y)) +
                                    Diff(At(X - 2, Y - 1), At(X, Y - 1)) + Diff(At(X, Y - 1), At(X + 2, Y - 1)) +
                                    Diff(At(X - 2, Y + 1), At(X, Y + 1)) + Diff(At(X, Y + 1), At(X + 2, Y + 1));
                        double gv = Diff(At(X, Y - 3), At(X, Y - 1)) + Diff(At(X, Y - 1), At(X, Y + 1)) + Diff(At(X, Y + 1), At(X, Y + 3)) +
                                    Diff(At(X - 1, Y - 2), At(X - 1, Y)) + Diff(At(X - 1, Y), At(X - 1, Y + 2)) +
                                    Diff(At(X + 1, Y - 2), At(X + 1, Y)) + Diff(At(X + 1, Y), At(X + 1, Y + 2));
                        Fill(X, Y,
                            new[] { (X - 3, Y), (X - 1, Y), (X + 1, Y), (X + 3, Y) },
                            new[] { (X, Y - 3), (X, Y - 1), (X, Y + 1), (X, Y + 3) }, gh, gv, near);
                    }
                });

                // 3. テクセル (周り 1 つ込み) = テクセルの中心の位置の 2 倍の絵 (バイリニア。2 倍なら 2 つの中点の平均、1 倍なら元の画素)。
                // 4. 戻し補正: シェーダーと同じバイリニアで描いた画素が元に合うよう、差をその画素が使うテクセルに分ける
                int TW = nx + 2, TH = ny + 2;
                double rx = (double)rw / nx, ry = (double)rh / ny;
                var res = new float[K][];
                System.Threading.Tasks.Parallel.For(0, ks.Length, ki =>
                {
                    int k = ks[ki];
                    var g = I2[k];
                    var tex = res[k] = new float[TW * TH * 4];
                    for (int v = -1; v <= ny; v++)
                    {
                        double Yf = Math.Min(Math.Max(2 * ((v + 0.5) * ry - 0.5 + M), 0), H2 - 1);
                        int Y0 = Math.Min((int)Yf, H2 - 2);
                        double fy = Yf - Y0;
                        for (int u = -1; u <= nx; u++)
                        {
                            double Xf = Math.Min(Math.Max(2 * ((u + 0.5) * rx - 0.5 + M), 0), W2 - 1);
                            int X0 = Math.Min((int)Xf, W2 - 2);
                            double fx = Xf - X0;
                            int o = ((v + 1) * TW + u + 1) * 4;
                            for (int c = 0; c < 4; c++)
                                tex[o + c] = (float)((1 - fy) * ((1 - fx) * g[At(X0, Y0) * 4 + c] + fx * g[At(X0 + 1, Y0) * 4 + c]) +
                                                     fy * ((1 - fx) * g[At(X0, Y0 + 1) * 4 + c] + fx * g[At(X0 + 1, Y0 + 1) * 4 + c]));
                        }
                    }

                    var f = pm[k];
                    // 画素 p の中心はテクセルの座標 (p + 0.5) × 倍率 − 0.5 (添え字は +1 ずれる)
                    void Taps(int p, double r, out int j, out double fr)
                    {
                        double a = (p + 0.5) * r - 0.5;
                        j = (int)Math.Floor(a + 1e-9);
                        fr = Math.Max(0, a - j);
                    }

                    var delta = new float[TW * TH * 4];
                    var norm = new float[TW * TH];
                    var ts = new int[4];
                    var ws = new double[4];
                    bool exact = (nx == 2 * rw || nx == rw) && (ny == 2 * rh || ny == rh);
                    for (int it = 0; it < (exact ? 1 : FracMagnifyCorrect); it++)
                    {
                        Array.Clear(delta, 0, delta.Length);
                        Array.Clear(norm, 0, norm.Length);
                        for (int y = 0; y < rh; y++)
                        {
                            Taps(y, (double)ny / rh, out int jy, out double fy);
                            for (int x = 0; x < rw; x++)
                            {
                                Taps(x, (double)nx / rw, out int jx, out double fx);
                                int t00 = (jy + 1) * TW + jx + 1;
                                (ts[0], ts[1], ts[2], ts[3]) = (t00, t00 + 1, t00 + TW, t00 + TW + 1);
                                (ws[0], ws[1], ws[2], ws[3]) = ((1 - fx) * (1 - fy), fx * (1 - fy), (1 - fx) * fy, fx * fy);
                                int q = ((y0 + y) * w + x0 + x) * 4;
                                for (int c = 0; c < 4; c++)
                                {
                                    double r0 = 0;
                                    for (int i = 0; i < 4; i++) r0 += ws[i] * tex[ts[i] * 4 + c];
                                    double e = f[q + c] - r0;
                                    for (int i = 0; i < 4; i++) delta[ts[i] * 4 + c] += (float)(ws[i] * e);
                                }

                                for (int i = 0; i < 4; i++) norm[ts[i]] += (float)ws[i];
                            }
                        }

                        for (int t = 0; t < norm.Length; t++)
                            if (norm[t] > 1e-6f)
                                for (int c = 0; c < 4; c++) tex[t * 4 + c] += delta[t * 4 + c] / norm[t];
                    }

                    for (int q = 0; q < tex.Length; q += 4)
                    {
                        float a = Mathf.Clamp01(tex[q + 3]);
                        tex[q + 3] = a;
                        for (int c = 0; c < 3; c++) tex[q + c] = Mathf.Clamp(tex[q + c], 0, a);
                    }
                });

                return res;
            }

            // 見た目の色の差の基準 (CIE76 の ΔE*ab。不透明度で重み付けし、不透明度の差は 1 を ΔE 100 として足す)。
            // よく使われる目安: ≤ 1 見分けられない、1–2 よく見ると分かる、2–10 ひと目で分かる、11–49 反対より似ている、100 正反対。
            // 「誤差とは呼べない色の違い」= ひと目で分かる範囲を超える差、「全く違う色」= 似ているより反対に近い差
            internal const float DiffColorDeltaE = 10f;
            internal const float OppositeColorDeltaE = 50f;

            static float SrgbToLinear(float c) => c <= 0.04045f ? c / 12.92f : (float)Math.Pow((c + 0.055) / 1.055, 2.4);
            static float LabF(float t) => t > 216f / 24389f ? (float)Math.Pow(t, 1.0 / 3) : (24389f / 27f * t + 16f) / 116f;

            /// <summary>乗算しない sRGB (0..1) → CIE L*a*b* (D65)。</summary>
            internal static void ToLab(float r, float g, float b, out float L, out float A, out float Bv)
            {
                r = SrgbToLinear(Mathf.Clamp01(r));
                g = SrgbToLinear(Mathf.Clamp01(g));
                b = SrgbToLinear(Mathf.Clamp01(b));
                float x = (0.4124f * r + 0.3576f * g + 0.1805f * b) / 0.95047f;
                float y = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                float z = (0.0193f * r + 0.1192f * g + 0.9505f * b) / 1.08883f;
                float fx = LabF(x), fy = LabF(y), fz = LabF(z);
                L = 116 * fy - 16;
                A = 500 * (fx - fy);
                Bv = 200 * (fy - fz);
            }

            internal static readonly float[] LinLut = BuildLinLut();

            static float[] BuildLinLut()
            {
                var t = new float[4097];
                for (int i = 0; i <= 4096; i++) t[i] = SrgbToLinear(i / 4096f);
                return t;
            }

            static float LinFast(float c)
            {
                if (c <= 0) return 0;
                if (c >= 1) return 1;
                float x = c * 4096f;
                int i = (int)x;
                return LinLut[i] + (LinLut[i + 1] - LinLut[i]) * (x - i);
            }

            static float LabFFast(float t) => t > 216f / 24389f ? (float)Math.Cbrt(t) : (24389f / 27f * t + 16f) / 116f;

            /// <summary>ToLab の速い版 (表引き・立方根)。</summary>
            internal static void ToLabFast(float r, float g, float b, out float L, out float A, out float Bv)
            {
                r = LinFast(r);
                g = LinFast(g);
                b = LinFast(b);
                float fx = LabFFast((0.4124f * r + 0.3576f * g + 0.1805f * b) / 0.95047f);
                float fy = LabFFast(0.2126f * r + 0.7152f * g + 0.0722f * b);
                float fz = LabFFast((0.0193f * r + 0.1192f * g + 0.9505f * b) / 1.08883f);
                L = 116 * fy - 16;
                A = 500 * (fx - fy);
                Bv = 200 * (fy - fz);
            }

            /// <summary>
            /// 乗算済みの 2 画素の差: ΔE (CIE76) × 不透明度の平均 と、不透明度の差 × 100 を合わせた長さ (LabDiff2 の平方根)。
            /// どちらかが透明なら不透明度の差だけ。縮小記録の「許容色変化量」はこの値。
            /// </summary>
            internal static float PremulDE(float r1, float g1, float b1, float a1, float r2, float g2, float b2, float a2)
            {
                float da = (a1 - a2) * AlphaDE;
                if (a1 <= 1e-4f || a2 <= 1e-4f) return Math.Abs(da);
                ToLabFast(r1 / a1, g1 / a1, b1 / a1, out float l1, out float x1, out float y1);
                ToLabFast(r2 / a2, g2 / a2, b2 / a2, out float l2, out float x2, out float y2);
                float am = (a1 + a2) * 0.5f;
                float e2 = ((l1 - l2) * (l1 - l2) + (x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2)) * am * am;
                return (float)Math.Sqrt(e2 + da * da);
            }

            /// <summary>情報量を数える幅 (画素)。</summary>
            internal const int InfoWindow = 16;

            /// <summary>
            /// 縮小の情報量のもと: 画素ごとの、横・縦の 1 画素あたりの色の変化 (ΔE、全色違いの最大) の累積和と、不透明な画素の数。
            /// 4 画素離れた両側のうち変化の小さい方で測る (1 画素ごとのノイズと、となりにある線・輪郭は数えない)。
            /// </summary>
            internal static unsafe (double[] x, double[] y, int[] opaque) InfoPrefix(float[][] pm, int w, int h)
            {
                const int Far = 4;
                int pw = w + 1;
                float[] gx = new float[w * h], gy = new float[w * h];
                var op = new bool[w * h];
                foreach (var f in pm)
                {
                    var lab = LabPremulImage(f);
                    System.Threading.Tasks.Parallel.For(0, h, y =>
                    {
                        fixed (float* lf = lab)
                        {
                            var l = (Unity.Mathematics.float4*)lf;
                            for (int x = 0; x < w; x++)
                            {
                                int q = y * w + x;
                                if (f[q * 4 + 3] <= 0) continue;
                                op[q] = true;
                                float Dist(int s) => DiceBurst.LabDE(l[q], l[s], AlphaDE);
                                float a = x >= Far ? Dist(q - Far) : float.MaxValue, b = x + Far < w ? Dist(q + Far) : float.MaxValue;
                                float c = y >= Far ? Dist(q - Far * w) : float.MaxValue, d = y + Far < h ? Dist(q + Far * w) : float.MaxValue;
                                float vx = Math.Min(a, b), vy = Math.Min(c, d);
                                if (vx < float.MaxValue) gx[q] = Math.Max(gx[q], vx / Far);
                                if (vy < float.MaxValue) gy[q] = Math.Max(gy[q], vy / Far);
                            }
                        }
                    });
                    BurstOps.Return(lab);
                }

                double[] sx = new double[pw * (h + 1)], sy = new double[pw * (h + 1)];
                var so = new int[pw * (h + 1)];
                for (int y = 0; y < h; y++)
                {
                    double rx = 0, ry = 0;
                    int ro = 0;
                    for (int x = 0; x < w; x++)
                    {
                        int q = y * w + x, o = (y + 1) * pw + x + 1;
                        rx += gx[q];
                        ry += gy[q];
                        if (op[q]) ro++;
                        sx[o] = sx[o - pw] + rx;
                        sy[o] = sy[o - pw] + ry;
                        so[o] = so[o - pw] + ro;
                    }
                }

                return (sx, sy, so);
            }

            /// <summary>乗算済み RGBA の絵 → (L, a, b, 不透明度) (透明な画素は L = a = b = 0)。</summary>
            internal static float[] LabPremulImage(float[] f) => BurstOps.LabPremul(f, LinLut);

            /// <summary>
            /// 縮小記録の判定に使う絵: まわり (5 × 5 のなめらかな平均) との差が小さい (許容色変化量 × ShrinkNoiseRatio まで)画素を、その平均にする。
            /// 1 画素ごとの細かな揺れ (ディザ・紙の質感など) は、同じ大きさの差でも面の色の差より見分けにくいので、縮小で消えてよいものとして数えない。
            /// 線・点・輪郭はまわりとの差が大きいのでそのまま残り、面の色のずれは今までどおり許容色変化量で判定する。
            /// </summary>
            /// <summary>見分けにくいノイズとみなす、まわりとの差の上限 (縮小記録の許容色変化量に対する割合)。</summary>
            const float ShrinkNoiseRatio = 0.7f;
            /// <summary>縮小した区間どうしの共有の許容誤差 (縮小記録の許容色変化量に対する割合)。</summary>
            const float ShrinkShareRatio = 0.4f;
            internal static float[][] ShrinkView(float[][] pm, int w, int h, float tol) =>
                pm.Select(f => ViewBurst.ShrinkView(f, w, h, tol * ShrinkNoiseRatio, AlphaDE, LinLut)).ToArray();

            /// <summary>LabPremulImage の 2 画素の PremulDE。</summary>
            internal static float LabDE(float[] l1, int o1, float[] l2, int o2)
            {
                float a1 = l1[o1 + 3], a2 = l2[o2 + 3], da = (a1 - a2) * AlphaDE;
                if (a1 <= 1e-4f || a2 <= 1e-4f) return Math.Abs(da);
                float am = (a1 + a2) * 0.5f, dl = l1[o1] - l2[o2], d1 = l1[o1 + 1] - l2[o2 + 1], d2 = l1[o1 + 2] - l2[o2 + 2];
                return (float)Math.Sqrt((dl * dl + d1 * d1 + d2 * d2) * am * am + da * da);
            }

            /// <summary>目立ち度の割り引き: まわりとの差 (ΔE) がこれだけあると、差が半分に見える。</summary>
            internal const float VisMaskDE = 25f;
            /// <summary>目立ち度: 1 画素の位置ずれ (となりの画素となら合う) の差を数える割合。</summary>
            internal const float VisShiftKeep = 0.3f;

            /// <summary>差 (ΔE) を、まわりとの差 con (輪郭・模様の強さ) で割り引いた目立ち度。</summary>
            internal static float Masked(float de, float con) => de / (1f + con / VisMaskDE);

            /// <summary>画素ごとの、上下左右のとなりとの差 (LabDE) の最大 (輪郭・模様の強さ)。lab は LabPremulImage・LabImage の形。</summary>
            /// <summary>不透明度の差 1 を何 ΔE とみなすか (色の差と合わせるとき)。</summary>
            internal static float AlphaDE = 100f;
            /// <summary>線対称の差のマップで、左右の線・輪郭の位置のずれを何画素まで許すか (手描きの左右は 1〜2 画素ずれていることが多い)。</summary>
            internal static int MirrorShiftR = 2;

            internal static float[] ContrastMap(float[] lab, int w, int h) => ViewBurst.Contrast(lab, w, h, AlphaDE);

            /// <summary>
            /// 目立ち度: 画素 qT (本当の絵 labT) に、別の絵 labS の (sx, sy) の色が描かれるときの、見た目の差の目立ちやすさ (ΔE)。
            /// 色の差 (ΔE × 不透明度の平均。不透明度の差は × 100) のうち、1 画素の位置ずれで説明できる分 (元のまわり 3 × 3 で一番近い色との差を
            /// 超える分) は VisShiftKeep だけ数え、輪郭・模様の所 (まわりとの差 conT) では割り引く (Masked)。
            /// 色違いごとに本当の色で測るので、インデックスを共有しても色違いごとに見た目で判定できる。
            /// </summary>
            /// <summary>つなぎ目の目立ち度で、1 画素の位置ずれの分を数える割合 (中より多め: 境目での線の段差は目立つ)。</summary>
            internal const float SeamShiftKeep = 0.5f;
            /// <summary>つなぎ目の目立ち度の割り引き (中の 2 倍の差で半分。輪郭の所でも、中より割り引かない)。</summary>
            internal const float SeamMaskDE = 50f;

            /// <summary>
            /// つなぎ目 (ブロックの辺) の目立ち度: Visibility と同じ考え方で、1 画素の位置ずれの分は SeamShiftKeep だけ数え、
            /// 輪郭・模様の所の割り引きは中の半分 (SeamMaskDE)。線が境目で途切れる (元のまわりにも同じ色が無い) なら大きく残る。
            /// 輪郭線のアンチエイリアスの僅かな違いでは、共有をやめない。
            /// </summary>
            internal static float SeamVisibility(float[] labT, int qT, float[] labS, int w, int h, int sx, int sy, float conT)
            {
                int oT = qT * 4;
                float D(int x, int y)
                {
                    if (x < 0 || y < 0 || x >= w || y >= h) return labT[oT + 3] * AlphaDE;
                    return LabDE(labT, oT, labS, (y * w + x) * 4);
                }

                float d0 = D(sx, sy);
                if (d0 <= 0) return 0;
                float dmin = d0;
                for (int oy = -1; oy <= 1; oy++)
                    for (int ox = -1; ox <= 1; ox++)
                        if (ox != 0 || oy != 0)
                            dmin = Math.Min(dmin, D(sx + ox, sy + oy));
                return (dmin + SeamShiftKeep * (d0 - dmin)) / (1f + conT / SeamMaskDE);
            }

            static unsafe double PairSum(float[] a, float[] blurred, float[] invW2, int w, int h, int B, int dx, int dy, int sx, int sy, int t, float shift, double bound)
            {
                fixed (float* pa = a, pb = blurred, iw = invW2)
                {
                    var c = new DiceBurst.PairCtx
                    {
                        a = (Unity.Mathematics.float4*)pa, b = shift > 0 ? (Unity.Mathematics.float4*)pb : null, invW2 = iw, w = w, h = h, B = B,
                        dx = dx, dy = dy, sx = sx, sy = sy, t = t, shift = shift, bound = bound,
                    };
                    DiceBurst.PairF.Invoke(&c, 0);
                    return c.sum;
                }
            }

            static unsafe double RingSum(float[] pm, int w, int h, int B, int dx, int dy, int sx, int sy, int t)
            {
                fixed (float* pa = pm)
                {
                    var c = new DiceBurst.PairCtx { a = (Unity.Mathematics.float4*)pa, w = w, h = h, B = B, dx = dx, dy = dy, sx = sx, sy = sy, t = t };
                    DiceBurst.RingF.Invoke(&c, 0);
                    return c.sum;
                }
            }

            /// <summary>
            /// 反転して重ねた相手との目立ち度 (Visibility、半径 MirrorShiftR)、つなぎ目の目立ち度 (SeamVisibility)、位置のずれでは説明できない分だけの目立ち度 (far)。
            /// これまでの値との大きい方を残す。
            /// </summary>
            internal static unsafe void MirrorVis(float[] lab, float[] con, int w, int h, bool vertical, int A, int ox, float[] vis, float[] raw, float[] far)
            {
                fixed (float* l = lab, co = con, v = vis, r = raw, fa = far)
                {
                    var c = new DiceBurst.VisCtx
                    {
                        lab = (Unity.Mathematics.float4*)l, con = co, vis = v, raw = r, far = fa, w = w, h = h, A = A, ox = ox, R = MirrorShiftR, vertical = vertical ? 1 : 0,
                        alphaDE = AlphaDE, keep = VisShiftKeep, maskDE = VisMaskDE, seamKeep = SeamShiftKeep, seamMaskDE = SeamMaskDE,
                    };
                    BurstOps.Run(DiceBurst.VisF, ref c, h);
                }
            }

            internal static float Visibility(float[] labT, int qT, float[] labS, int w, int h, int sx, int sy, float conT, int shiftR = 1)
            {
                int oT = qT * 4;
                float D(int x, int y)
                {
                    if (x < 0 || y < 0 || x >= w || y >= h) return labT[oT + 3] * AlphaDE;
                    return LabDE(labT, oT, labS, (y * w + x) * 4);
                }

                float d0 = D(sx, sy);
                if (d0 <= 0) return 0;
                float dmin = d0;
                for (int oy = -shiftR; oy <= shiftR; oy++)
                    for (int ox = -shiftR; ox <= shiftR; ox++)
                        if (ox != 0 || oy != 0)
                            dmin = Math.Min(dmin, D(sx + ox, sy + oy));
                return Masked(dmin + VisShiftKeep * (d0 - dmin), conT);
            }

            /// <summary>
            /// 目立ち度 (両向き): Visibility に加えて、元の色が本当の絵のまわり (xT, yT の shiftR 画素以内) にも無いか調べる。
            /// 元にだけある点・線 (本当の絵の平らな所に、元の模様が持ち込まれる) は、元のまわりに本当の色があっても目立つ。
            /// </summary>
            internal static float VisibilityBoth(float[] labT, int qT, float[] labS, int w, int h, int sx, int sy, int xT, int yT, float conT, int shiftR = 1)
            {
                float v = Visibility(labT, qT, labS, w, h, sx, sy, conT, shiftR);
                if (sx < 0 || sy < 0 || sx >= w || sy >= h) return v;
                int oS = (sy * w + sx) * 4;
                float d0 = LabDE(labS, oS, labT, qT * 4);
                if (d0 <= 0) return v;
                float dmin = d0;
                for (int oy = -shiftR; oy <= shiftR; oy++)
                    for (int ox = -shiftR; ox <= shiftR; ox++)
                    {
                        if (ox == 0 && oy == 0) continue;
                        int x = xT + ox, y = yT + oy;
                        if (x < 0 || y < 0 || x >= w || y >= h) continue;
                        dmin = Math.Min(dmin, LabDE(labS, oS, labT, (y * w + x) * 4));
                    }

                return Math.Max(v, Masked(dmin + VisShiftKeep * (d0 - dmin), conT));
            }

            /// <summary>乗算しない RGBA の絵 → (L, a, b, 不透明度)。</summary>
            static float[] LabImage(float[] straight)
            {
                return DiceBurst.LabStraight(straight, LinLut);
            }

            /// <summary>2 つの画素の ΔE (不透明度の平均で重み付け) と、不透明度の差 × 100 の 2 乗和。f が null なら透明。</summary>
            static float LabDiff2(float[] f1, int o1, float a1, float[] f2, int o2, float a2)
            {
                float am = (a1 + a2) * 0.5f, da = (a1 - a2) * AlphaDE;
                if (f1 == null || f2 == null) return da * da;
                float dl = f1[o1] - f2[o2], d1 = f1[o1 + 1] - f2[o2 + 1], d2 = f1[o1 + 2] - f2[o2 + 2];
                return (dl * dl + d1 * d1 + d2 * d2) * am * am + da * da;
            }

            /// <summary>
            /// 範囲 (sx, sy, cw, ch) をテクセル nx × ny で記録し (FitTexels)、向き t で範囲 (dx, dy) に描いたとき (共有するブロックと同じ:
            /// 共有先の画素 (i, j) は元の Xf(t) の位置) の、共有先の元の画素との差の最大 (どの色違いでも。ΔE と不透明度の差 (PremulDE)。
            /// どちらも透明な画素は数えない)。maxLimit を超えたら打ち切る。
            /// </summary>
            static float CrossFitMax(float[][] pm, int w, int h, int sx, int sy, int dx, int dy, int cw, int ch, int nx, int ny, int t, float maxLimit)
            {
                var axX = FitAxis.Get(cw, nx);
                var axY = FitAxis.Get(ch, ny);
                float maxErr = 0;
                int need = (axX.m + 2) * (axY.m + 2) * 4;
                if (s_fitTex == null || s_fitTex.Length < need) s_fitTex = new float[need];
                foreach (var f in pm)
                {
                    Fit(f, w, h, sx, sy, axX, axY, dx, dy, t, maxLimit, ref maxErr, s_fitTex);
                    if (maxErr > maxLimit) return maxErr;
                }

                return maxErr;
            }

            /// <summary>
            /// 画像の最適加工 (仕上げ): 決まった並べ方で、ぎりぎり縮小記録・共有できなかったブロックを、少しだけ描き直して通るようにする。
            /// 1. 縮小記録: ほぼ平らなのに数画素 (影の 1 画素の突起など) だけ外れて縮小できないブロックは、その画素を縮小して引き伸ばした色にする
            /// 2. 共有 (線対称): 対称な位置のブロックと、数画素だけ違う・全体がわずかに違うブロックは、違う所を反対側の色にそろえる
            /// どちらも、描き直した画素の外側 2 画素 (となりのブロック) に、変えた量の 1/2・1/4 を足してなじませる (続いていた線は薄れて途切れない)。
            /// 色違いは全部同じ画素を描き直す (インデックスの対応を崩さない)。色違いごとに絵が違う所 (バッジなど) と、不透明でない画素があるブロックは変えない。
            /// 戻り値 = 描き直したブロックの数。
            /// </summary>
            internal static int TouchUp(Color32[][] src, int w, int h, DiceLayout lay, int mirrorX, int mirrorY, int redrawPixels, float spotDeltaE, float shrinkMaxStep /* ΔE */, float tol,
                int fb, bool[][] variantDiff, out int shrinkFixed, out int shareFixed, out int spotFixed)
            {
                shrinkFixed = shareFixed = spotFixed = 0;
                int K = src.Length, B = lay.block, n = w * h;
                if (B <= 0) return 0;
                var pm = new float[K][];
                for (int k = 0; k < K; k++)
                {
                    pm[k] = new float[n * 4];
                    for (int i = 0; i < n; i++)
                    {
                        var c = src[k][i];
                        float a = c.a / 255f;
                        pm[k][i * 4] = c.r / 255f * a;
                        pm[k][i * 4 + 1] = c.g / 255f * a;
                        pm[k][i * 4 + 2] = c.b / 255f * a;
                        pm[k][i * 4 + 3] = a;
                    }
                }

                // そのまま (縮小・拡大・共有なし、全色違い) アトラスに入っている画素
                var plain = new bool[n];
                for (int r = 0; r < lay.Count; r++)
                {
                    int o = r * Stride, t = lay.rects[o + 6];
                    if ((t & ReuseFlag) != 0 || Resized(t) || lay.MaskOf(r) != 0) continue;
                    for (int y = Math.Max(0, lay.rects[o + 1]); y < Math.Min(h, lay.rects[o + 1] + lay.rects[o + 3]); y++)
                        for (int x = Math.Max(0, lay.rects[o]); x < Math.Min(w, lay.rects[o] + lay.rects[o + 2]); x++)
                            plain[y * w + x] = true;
                }

                var changed = new bool[n];
                bool BlockOk(int x0, int y0, bool needPlain)
                {
                    if (x0 < 0 || y0 < 0 || x0 + B > w || y0 + B > h) return false;
                    for (int y = y0; y < y0 + B; y++)
                        for (int x = x0; x < x0 + B; x++)
                        {
                            int q = y * w + x;
                            if (needPlain && !plain[q] || changed[q]) return false;
                            for (int k = 0; k < K; k++)
                                if (pm[k][q * 4 + 3] < 0.95f || variantDiff != null && variantDiff[k][q]) return false;
                        }

                    return true;
                }

                float MaxDiff(int q1, int q2)
                {
                    float m = 0;
                    for (int k = 0; k < K; k++)
                        for (int c = 0; c < 3; c++)
                            m = Math.Max(m, Math.Abs(pm[k][q1 * 4 + c] - pm[k][q2 * 4 + c]));
                    return m;
                }

                // 画素 q を色 (色違いごと) にし、外側 2 画素へ変えた量の 1/2・1/4 を足す (続いていた線・わずかな色の差は、なじませる)
                void Apply(List<(int q, float[][] col)> list, int x0, int y0)
                {
                    var before = list.Select(e => Enumerable.Range(0, K).Select(k => new[] { pm[k][e.q * 4], pm[k][e.q * 4 + 1], pm[k][e.q * 4 + 2] }).ToArray()).ToList();
                    for (int e = 0; e < list.Count; e++)
                    {
                        int q = list[e].q;
                        changed[q] = true;
                        for (int k = 0; k < K; k++)
                            for (int c = 0; c < 3; c++)
                                pm[k][q * 4 + c] = list[e].col[k][c];
                    }

                    for (int e = 0; e < list.Count; e++)
                    {
                        int q = list[e].q, x = q % w, y = q / w;
                        foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                            for (int s = 1; s <= 2; s++)
                            {
                                int nx = x + dx * s, ny = y + dy * s;
                                if (nx < 0 || ny < 0 || nx >= w || ny >= h) break;
                                if (nx >= x0 && ny >= y0 && nx < x0 + B && ny < y0 + B) break; // ブロックの中は描き直した色のまま
                                int r = ny * w + nx;
                                if (changed[r] || pm[0][r * 4 + 3] <= 0) break;
                                // 変える前の画素と似た色 (続いていた線・同じ面) のときだけ
                                float near = 0;
                                for (int k = 0; k < K; k++)
                                    for (int c = 0; c < 3; c++)
                                        near = Math.Max(near, Math.Abs(pm[k][r * 4 + c] - before[e][k][c]));
                                if (near > 0.12f) break;
                                float wgt = s == 1 ? 0.5f : 0.25f;
                                for (int k = 0; k < K; k++)
                                {
                                    float a = pm[k][r * 4 + 3];
                                    for (int c = 0; c < 3; c++)
                                        pm[k][r * 4 + c] = Mathf.Clamp(pm[k][r * 4 + c] + (list[e].col[k][c] - before[e][k][c]) * wgt, 0, a);
                                }
                            }
                    }
                }

                int maxPx = redrawPixels;
                int minTex = Texels(B, ShrinkDensities[0], fb);
                int gx0 = ((lay.gridX % B) + B) % B, gy0 = ((lay.gridY % B) + B) % B;

                // ---- 1. 縮小記録
                // ブロックごとに、まわり pad 画素までの写しの上で試す (Fit が読むのは pad 画素まで。画像の外は端の画素を伸ばす)
                var fitAx = FitAxis.Get(B, minTex);
                int pad = Math.Max(2, Math.Max(-fitAx.lo[0], fitAx.hi[minTex + 1] - B)), PS = B + 2 * pad;
                List<(int q, float[][] col)> TryShrink(int x0, int y0)
                {
                    if (!BlockOk(x0, y0, true)) return null;
                    if (CrossFitMax(pm, w, h, x0, y0, x0, y0, B, B, minTex, minTex, 0, shrinkMaxStep) <= shrinkMaxStep) return null;
                    var work = new float[K][];
                    for (int k = 0; k < K; k++)
                    {
                        work[k] = new float[PS * PS * 4];
                        for (int j = 0; j < PS; j++)
                            for (int i = 0; i < PS; i++)
                                Array.Copy(pm[k], (Mathf.Clamp(y0 - pad + j, 0, h - 1) * w + Mathf.Clamp(x0 - pad + i, 0, w - 1)) * 4, work[k], (j * PS + i) * 4, 4);
                    }

                    var outl = new HashSet<int>(); // 写しの中の画素
                    var rec = new float[K][];
                    for (int k = 0; k < K; k++) rec[k] = new float[B * B * 4];
                    bool okFix = false;
                    for (int round = 0; round < 3; round++)
                    {
                        for (int k = 0; k < K; k++)
                        {
                            var tx = FitTexels(work[k], PS, PS, pad, pad, fitAx, fitAx);
                            int tw = minTex + 2;
                            for (int j = 0; j < B; j++)
                                for (int i = 0; i < B; i++)
                                {
                                    int i0 = fitAx.j0[i], j0 = fitAx.j0[j];
                                    float fx = fitAx.f[i], fy = fitAx.f[j];
                                    int a00 = ((j0 + 1) * tw + i0 + 1) * 4, a10 = a00 + 4, a01 = a00 + tw * 4, a11 = a01 + 4;
                                    for (int c = 0; c < 4; c++)
                                        rec[k][(j * B + i) * 4 + c] = (tx[a00 + c] * (1 - fx) + tx[a10 + c] * fx) * (1 - fy) + (tx[a01 + c] * (1 - fx) + tx[a11 + c] * fx) * fy;
                                }
                        }

                        // 外れた画素 (どれかの色違いで差が縮小の限度を超える) を、引き伸ばした色にする
                        bool any = false;
                        for (int j = 0; j < B && outl.Count <= maxPx; j++)
                            for (int i = 0; i < B; i++)
                            {
                                int q = (pad + j) * PS + pad + i;
                                float d = 0;
                                for (int k = 0; k < K; k++)
                                {
                                    int o = (j * B + i) * 4;
                                    d = Math.Max(d, PremulDE(rec[k][o], rec[k][o + 1], rec[k][o + 2], rec[k][o + 3], work[k][q * 4], work[k][q * 4 + 1], work[k][q * 4 + 2], work[k][q * 4 + 3]));
                                }

                                if (d <= shrinkMaxStep * 0.9f) continue;
                                outl.Add(q);
                                any = true;
                                for (int k = 0; k < K; k++)
                                    for (int c = 0; c < 3; c++)
                                        work[k][q * 4 + c] = Mathf.Clamp(rec[k][(j * B + i) * 4 + c], 0, 1);
                            }

                        if (outl.Count > maxPx) return null;
                        bool fit = CrossFitMax(work, PS, PS, pad, pad, pad, pad, B, B, minTex, minTex, 0, shrinkMaxStep) <= shrinkMaxStep;
                        if (any && !fit) continue;
                        okFix = outl.Count > 0 && fit;
                        break;
                    }

                    // 縮小に任せるには、ブロックの中に急な色の変わり目 (となり (右・上) との差が縮小の限度を超える所) が無いこと
                    for (int y = y0; y < y0 + B && okFix; y++)
                        for (int x = x0; x < x0 + B && okFix; x++)
                        {
                            int q = (y - y0 + pad) * PS + x - x0 + pad;
                            for (int k = 0; k < K && okFix; k++)
                            {
                                var f = work[k];
                                if (x + 1 < w && PremulDE(f[q * 4], f[q * 4 + 1], f[q * 4 + 2], f[q * 4 + 3], f[q * 4 + 4], f[q * 4 + 5], f[q * 4 + 6], f[q * 4 + 7]) > shrinkMaxStep) okFix = false;
                                int u = (q + PS) * 4;
                                if (y + 1 < h && PremulDE(f[q * 4], f[q * 4 + 1], f[q * 4 + 2], f[q * 4 + 3], f[u], f[u + 1], f[u + 2], f[u + 3]) > shrinkMaxStep) okFix = false;
                            }
                        }

                    return !okFix ? null : outl.Select(q => ((q / PS - pad + y0) * w + q % PS - pad + x0, Enumerable.Range(0, K).Select(k => new[] { work[k][q * 4], work[k][q * 4 + 1], work[k][q * 4 + 2] }).ToArray())).ToList();
                }

                if (maxPx > 0 && shrinkMaxStep > 0 && minTex < B)
                {
                    var at = new List<(int x, int y)>();
                    for (int y0 = gy0 - B; y0 < h; y0 += B)
                        for (int x0 = gx0 - B; x0 < w; x0 += B) at.Add((x0, y0));
                    // 先に全部を並列に試し、前から順に描き直す。先に描き直したブロックが近くにあれば、そこだけ試し直す
                    var tries = new List<(int q, float[][] col)>[at.Count];
                    System.Threading.Tasks.Parallel.For(0, at.Count, i => tries[i] = TryShrink(at[i].x, at[i].y));
                    var done = new List<(int x, int y)>();
                    int reach = B + pad + 2;
                    for (int i = 0; i < at.Count; i++)
                    {
                        var (x0, y0) = at[i];
                        var fix = done.Any(d => Math.Abs(d.x - x0) < reach && Math.Abs(d.y - y0) < reach) ? TryShrink(x0, y0) : tries[i];
                        if (fix == null) continue;
                        Apply(fix, x0, y0);
                        done.Add((x0, y0));
                        shrinkFixed++;
                        ShareDiag?.AppendLine($"    touchup shrink {x0},{y0} px {fix.Count}");
                    }
                }

                // ---- 2. 共有 (線対称): 対称な位置のブロックとの違いが小さいブロック
                foreach (bool vert in new[] { true, false })
                {
                    int S = vert ? mirrorX : mirrorY;
                    if (S < 0 || maxPx <= 0) continue;
                    for (int y0 = gy0 - B; y0 < h; y0 += B)
                        for (int x0 = gx0 - B; x0 < w; x0 += B)
                        {
                            int a0 = vert ? x0 : y0;
                            int p0 = S - (a0 + B - 1); // 相手のブロックの始まり
                            if (p0 >= a0) continue; // 反対側 (後の側) のブロックだけ
                            int px = vert ? p0 : x0, py = vert ? y0 : p0;
                            if (!BlockOk(x0, y0, true) || !BlockOk(px, py, false)) continue;
                            var bad = new List<int>();
                            double se = 0;
                            for (int j = 0; j < B; j++)
                                for (int i = 0; i < B; i++)
                                {
                                    int q = (y0 + j) * w + x0 + i;
                                    int si = vert ? B - 1 - i : i, sj = vert ? j : B - 1 - j;
                                    int qs = (py + sj) * w + px + si;
                                    float d = MaxDiff(q, qs);
                                    if (d > tol * 2.5f) bad.Add(q);
                                    else se += d * d;
                                }

                            double rms = Math.Sqrt(se / (B * B));
                            // 数画素だけ違う、または全体がわずかに違う (許容誤差の、描き直す画素の数 3 で 1.4 倍、10 で 2.5 倍まで)
                            bool few = bad.Count > 0 && bad.Count <= maxPx && rms <= tol;
                            bool drift = bad.Count == 0 && rms > tol * 0.5 && rms <= tol * (1 + 1.5 * Math.Min(1, maxPx / 10.24));
                            ShareDiag?.AppendLine($"    touchcand {x0},{y0} bad {bad.Count} rms {rms * 100:F2} few {few} drift {drift}");
                            if (!few && !drift) continue;
                            var list = new List<(int q, float[][] col)>();
                            for (int j = 0; j < B; j++)
                                for (int i = 0; i < B; i++)
                                {
                                    int q = (y0 + j) * w + x0 + i;
                                    if (few && !bad.Contains(q)) continue;
                                    int si = vert ? B - 1 - i : i, sj = vert ? j : B - 1 - j;
                                    int qs = (py + sj) * w + px + si;
                                    list.Add((q, Enumerable.Range(0, K).Select(k => new[] { pm[k][qs * 4], pm[k][qs * 4 + 1], pm[k][qs * 4 + 2] }).ToArray()));
                                }

                            Apply(list, x0, y0);
                            shareFixed++;
                            ShareDiag?.AppendLine($"    touchup share {x0},{y0} <- {px},{py} {(few ? "few" : "drift")} {list.Count}");
                        }
                }

                // ---- 3. 共有したブロックの点: 共有元にだけある小さな違い (影のはみ出しなど) は、共有先では元に無い点になる。
                // 違いが spotDeltaE 以上で、そのブロックのふつうの違い (中央値) の 2 倍以上の画素は、
                // 共有元・共有先の両方を中間の色にして、どちらでも目立たなくする
                if (spotDeltaE < SpriteVariantBuildSettings.SpotOff) spotFixed = SoftenShareSpots(pm, w, h, lay, spotDeltaE, changed, variantDiff);

                for (int k = 0; k < K; k++)
                    for (int i = 0; i < n; i++)
                    {
                        float a = pm[k][i * 4 + 3];
                        if (a <= 0) continue;
                        var c = src[k][i];
                        src[k][i] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(pm[k][i * 4] / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(pm[k][i * 4 + 1] / a * 255f), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(pm[k][i * 4 + 2] / a * 255f), 0, 255), c.a);
                    }

                return shrinkFixed + shareFixed + (spotFixed > 0 ? 1 : 0);
            }

            /// <summary>乗算済みの 2 画素 (色違いごと) の ΔE の最大 (どちらかが透明なら 0)。</summary>
            static float DeltaEMax(float[][] pm, int q1, int q2)
            {
                float m = 0;
                foreach (var f in pm)
                {
                    float a1 = f[q1 * 4 + 3], a2 = f[q2 * 4 + 3];
                    if (a1 <= 0 || a2 <= 0) continue;
                    ToLab(f[q1 * 4] / a1, f[q1 * 4 + 1] / a1, f[q1 * 4 + 2] / a1, out float l1, out float x1, out float y1);
                    ToLab(f[q2 * 4] / a2, f[q2 * 4 + 1] / a2, f[q2 * 4 + 2] / a2, out float l2, out float x2, out float y2);
                    m = Math.Max(m, (float)Math.Sqrt((l1 - l2) * (l1 - l2) + (x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2)));
                }

                return m;
            }

            /// <summary>
            /// 共有したブロックの点をやわらげる (TouchUp の 3.)。全部の色違いで同じ共有元を指す共有先の画素のうち、共有元との違い (ΔE) が
            /// 下限以上で、その区間のふつうの違い (中央値) の 2 倍以上のものは、共有元・共有先の両方を中間の色にする。
            /// 大きさを変えた区間・不透明でない画素・色違いごとに絵が違う所は変えない。戻り値 = 変えた画素の数。
            /// </summary>
            static int SoftenShareSpots(float[][] pm, int w, int h, DiceLayout lay, float thr, bool[] changed, bool[][] variantDiff)
            {
                int K = pm.Length, fixedPx = 0;
                for (int r = 0; r < lay.Count; r++)
                {
                    int o = r * Stride, t = lay.rects[o + 6];
                    if ((t & ReuseFlag) == 0 || Resized(t) || lay.MaskOf(r) != 0) continue;
                    var pairs = new List<(int q, int qs, float de)>();
                    for (int y = Math.Max(0, lay.rects[o + 1]); y < Math.Min(h, lay.rects[o + 1] + lay.rects[o + 3]); y++)
                        for (int x = Math.Max(0, lay.rects[o]); x < Math.Min(w, lay.rects[o] + lay.rects[o + 2]); x++)
                        {
                            if (lay.RectOf(x, y) != r) continue;
                            int ta = lay.WorkToAtlas(x, y);
                            if (ta < 0) continue;
                            lay.AtlasToWork(ta % lay.atlasWidth, ta / lay.atlasWidth, out int sx, out int sy);
                            if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                            int sr = lay.RectOf(sx, sy);
                            if (sr < 0 || Resized(lay.rects[sr * Stride + 6])) continue;
                            int q = y * w + x, qs = sy * w + sx;
                            if (q == qs) continue;
                            bool ok = true;
                            for (int k = 0; k < K && ok; k++)
                                if (pm[k][q * 4 + 3] < 0.95f || pm[k][qs * 4 + 3] < 0.95f || variantDiff != null && (variantDiff[k][q] || variantDiff[k][qs])) ok = false;
                            if (!ok) continue;
                            pairs.Add((q, qs, DeltaEMax(pm, q, qs)));
                        }

                    if (pairs.Count == 0) continue;
                    var sorted = pairs.Select(e => e.de).OrderBy(v => v).ToArray();
                    float median = sorted[sorted.Length / 2];
                    foreach (var (q, qs, de) in pairs)
                    {
                        if (de < thr || de < median * 2 || changed[q] || changed[qs]) continue;
                        for (int k = 0; k < K; k++)
                            for (int c = 0; c < 3; c++)
                            {
                                float m = (pm[k][q * 4 + c] + pm[k][qs * 4 + c]) * 0.5f;
                                pm[k][q * 4 + c] = pm[k][qs * 4 + c] = m;
                            }

                        changed[q] = changed[qs] = true;
                        fixedPx++;
                    }
                }

                ShareDiag?.AppendLine($"    touchup spots {fixedPx}");
                return fixedPx;
            }

            /// <summary>
            /// 共有先の境目をなじませる (画像の最適加工): 共有したブロックは共有元の絵で描かれるので、となりのブロックとの境で色がずれることがある。
            /// 境で、共有したブロックの描かれる色ととなりの画素の差が thr (ΔE) 以上で、となりの画素が
            /// 共有したブロックの元の色と同じ面 (ΔE 10 以内) なら、「描かれる色 − 元の色」をとなりへ足す (境でそのまま、8 画素先で 0)。
            /// ずれは境のまわり 5 × 5 の共有の画素の中央値 (共有元にだけある点などは広げない)。
            /// 広げるのは同じ面 (となりの画素の色から ΔE 10 以内) の、共有しない区間の不透明な画素だけ (線・ほかの共有・色違いごとのブロックは
            /// 変えない。縮小・拡大した区間は、なめらかな変化なので変えてよい: アトラスに入れるときにテクセルを解き直す)。戻り値 = 変えた画素の数。
            /// </summary>
            public int HarmonizeShareSeams(Color32[][] work, int w, int h, float thr)
            {
                const int D = 8;
                int K = work.Length, n = w * h;
                var pm = new float[K][];
                for (int k = 0; k < K; k++)
                {
                    pm[k] = new float[n * 4];
                    for (int i = 0; i < n; i++)
                    {
                        var c = work[k][i];
                        float a = c.a / 255f;
                        pm[k][i * 4] = c.r / 255f * a;
                        pm[k][i * 4 + 1] = c.g / 255f * a;
                        pm[k][i * 4 + 2] = c.b / 255f * a;
                        pm[k][i * 4 + 3] = a;
                    }
                }

                // 画素の種類: 1 = 共有 (全色違いで同じ元)、2 = 共有しない区間の不透明な画素 (変えてよい)、0 = それ以外
                var kind = new byte[n];
                var srcOf = new int[n];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int q = y * w + x;
                        srcOf[q] = -1;
                        int r = RectOf(x, y);
                        if (r < 0 || MaskOf(r) != 0) continue;
                        bool same = true;
                        for (int k = 1; k < K && same; k++) same = RectOf(x, y, k) == r;
                        if (!same) continue;
                        int t = rects[r * Stride + 6];
                        bool opaque = true;
                        for (int k = 0; k < K && opaque; k++) opaque = pm[k][q * 4 + 3] >= 0.95f;
                        if (!opaque) continue;
                        if ((t & ReuseFlag) != 0)
                        {
                            int ta = WorkToAtlas(x, y);
                            if (ta < 0) continue;
                            AtlasToWork(ta % atlasWidth, ta / atlasWidth, out int sx, out int sy);
                            if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                            kind[q] = 1;
                            srcOf[q] = sy * w + sx;
                        }
                        else kind[q] = 2; // 縮小・拡大した区間もなめらかな変化なのでよい (アトラスに入れるときにテクセルを解き直す)
                    }

                // 種: 共有の画素ととなりの変えてよい画素の組 (境で色がずれていて、となりが同じ面)
                var delta = new float[n * K * 3]; // 画素ごとに足す量 (色違い × RGB、乗算済み)
                var dist = new int[n];
                var refQ = new int[n]; // 広げる元の画素 (同じ面かを測る基準)
                for (int i = 0; i < n; i++) dist[i] = int.MaxValue;
                var queue = new Queue<int>();
                var nb = new[] { (1, 0), (-1, 0), (0, 1), (0, -1) };
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int q = y * w + x;
                        if (kind[q] != 1) continue;
                        int qs = srcOf[q];
                        foreach (var (dx, dy) in nb)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                            int p = ny * w + nx;
                            if (kind[p] != 2 || dist[p] == 1) continue;
                            if (DeltaEMax(pm, q, p) > DiffColorDeltaE) continue; // 元は別の面 (線など)
                            // ずれは、境のまわり 5 × 5 の共有の画素の「描かれる色 − 元の色」の中央値 (点のような小さな違いは広げない)
                            var d = SeamDelta(x, y);
                            if (d == null) continue;
                            // 境で目立つほどずれているか (となりの画素と、ずれを足した共有の画素の ΔE)
                            float de = 0;
                            for (int k = 0; k < K; k++)
                            {
                                float a = pm[k][q * 4 + 3];
                                ToLab((pm[k][q * 4] + d[k * 3]) / a, (pm[k][q * 4 + 1] + d[k * 3 + 1]) / a, (pm[k][q * 4 + 2] + d[k * 3 + 2]) / a, out float l1, out float a1, out float b1);
                                float pa = pm[k][p * 4 + 3];
                                ToLab(pm[k][p * 4] / pa, pm[k][p * 4 + 1] / pa, pm[k][p * 4 + 2] / pa, out float l2, out float a2, out float b2);
                                de = Math.Max(de, (float)Math.Sqrt((l1 - l2) * (l1 - l2) + (a1 - a2) * (a1 - a2) + (b1 - b2) * (b1 - b2)));
                            }

                            if (de < thr) continue;
                            dist[p] = 1;
                            refQ[p] = p;
                            Array.Copy(d, 0, delta, p * K * 3, K * 3);
                            queue.Enqueue(p);
                        }
                    }

                float[] SeamDelta(int x0, int y0)
                {
                    int r0 = RectOf(x0, y0);
                    var vals = new List<float>[K * 3];
                    for (int i = 0; i < vals.Length; i++) vals[i] = new List<float>();
                    for (int y = Math.Max(0, y0 - 2); y <= Math.Min(h - 1, y0 + 2); y++)
                        for (int x = Math.Max(0, x0 - 2); x <= Math.Min(w - 1, x0 + 2); x++)
                        {
                            int q = y * w + x;
                            if (kind[q] != 1 || RectOf(x, y) != r0) continue;
                            int qs = srcOf[q];
                            for (int k = 0; k < K; k++)
                                for (int c = 0; c < 3; c++)
                                    vals[k * 3 + c].Add(pm[k][qs * 4 + c] - pm[k][q * 4 + c]);
                        }

                    if (vals[0].Count < 5) return null;
                    var d = new float[K * 3];
                    for (int i = 0; i < d.Length; i++)
                    {
                        vals[i].Sort();
                        d[i] = vals[i][vals[i].Count / 2];
                    }

                    return d;
                }

                // 同じ面を伝って D 画素まで広げる (近い種が先)
                while (queue.Count > 0)
                {
                    int p = queue.Dequeue();
                    if (dist[p] >= D) continue;
                    int x = p % w, y = p / w;
                    foreach (var (dx, dy) in nb)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        int u = ny * w + nx;
                        if (kind[u] != 2 || dist[u] != int.MaxValue) continue;
                        if (DeltaEMax(pm, refQ[p], u) > DiffColorDeltaE) continue; // 線・別の面で止める
                        dist[u] = dist[p] + 1;
                        refQ[u] = refQ[p];
                        Array.Copy(delta, p * K * 3, delta, u * K * 3, K * 3);
                        queue.Enqueue(u);
                    }
                }

                int changedPx = 0;
                for (int q = 0; q < n; q++)
                {
                    if (dist[q] == int.MaxValue) continue;
                    float wgt = 1f - (dist[q] - 1) / (float)D;
                    changedPx++;
                    for (int k = 0; k < K; k++)
                    {
                        float a = pm[k][q * 4 + 3];
                        var c = work[k][q];
                        float r = Mathf.Clamp(pm[k][q * 4] + delta[(q * K + k) * 3] * wgt, 0, a);
                        float g = Mathf.Clamp(pm[k][q * 4 + 1] + delta[(q * K + k) * 3 + 1] * wgt, 0, a);
                        float b = Mathf.Clamp(pm[k][q * 4 + 2] + delta[(q * K + k) * 3 + 2] * wgt, 0, a);
                        work[k][q] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(r / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(g / a * 255f), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(b / a * 255f), 0, 255), c.a);
                    }
                }

                return changedPx;
            }

            public void WriteTo(SvcSetData data)
            {
                data.diceBlock = block;
                data.diceRects = rects;
                data.diceMasks = masks;
                data.diceOverlay = unitFrom < Count ? unitFrom : 0;
                data.diceBilinear = bilinear;
                if (data.report != null)
                {
                    data.report.gridOffsetX = gridX;
                    data.report.gridOffsetY = gridY;
                }
            }
        }
    }
}
