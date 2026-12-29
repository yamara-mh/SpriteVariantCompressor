using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    // カラーシフトの色違い特有のブロックの使い回し: 同じ絵 (トランプの記号・数字など) は 1 つだけ記録して、ほかの色違い・ほかの位置・反転した向きでも指す。
    public static partial class SpriteVariantBuilder
    {
        /// <summary>これより小さい一続きの違いは、切らずに 1 つのブロックにする (一辺の画素)。大きいものは格子の大きさに切る。</summary>
        const int UnitWhole = 64;
        const int UnitJoin = 2;           // 違う画素を広げる幅 (これの 2 倍までのすき間はつながる)
        const float UnitDiff = 6f / 255f; // 色がこれより違う画素を「違う」とみなす
        const float UnitGain = 0.95f;     // 使い回すと、格子のブロックよりこの割合まで小さくなるときに使う
        const float UnitTolerance = 0.6f; // 使い回してよい差 (カラーシフトの許容誤差に対する倍率)。圧縮の誤差が重なる分だけ厳しくする
        const int UnitSlack = 2;          // 大きさがこれだけ違う範囲まで、同じ絵かを比べる
        const int RoughLimit = 45, RoughBest = 4; // 同じ絵を探すとき: 色の差 (RMS) がこれを超えたら比べない。近い順にこの数だけ細かく比べる
        const int QuadBytes = 100;        // 描く四角形 1 つ分のメモリの目安
        // 共通の絵を基準にする条件: 画素の色が、色違いの何割で同じか。1 枚を基準にするより違う画素が増えない (この倍率まで)。どの色違いとも、この割合より違う
        const float CommonAgree = 0.7f, CommonGain = 1.02f, CommonOwn = 0.002f;
        const int CommonDiff = 8, CommonMin = 4, CommonRounds = 4, CommonReach = 12;

        /// <summary>色違い特有のブロックを描く場所。絵は slot 番のものを、向き turn (0 = そのまま、2 = 180°、4 = 左右反転、6 = 上下反転) で描く。</summary>
        internal struct OwnPlace
        {
            public long mask;
            public RectInt rect;
            public int slot, turn;
        }

        /// <summary>
        /// 色違いの多くで同じ色の画素を集めた絵 (トランプなら無地のカード)。1 枚の色違いを基準にすると、その絵にしか無い物を、ほかの全部の色違いで消すことになる。
        /// 絵の大部分が同じでない組 (昼・夕・夜や色替え) では null。
        /// </summary>
        internal static Color32[] CommonPicture(Color32[][] src, int W, int H, out float agree, bool evenIfVariant = false)
        {
            int K = src.Length, n = W * H;
            agree = 0;
            if (K < CommonMin) return null;
            var near = new byte[n * K]; // 画素ごと・色違いごとの、同じ色の色違いの数 (0 = どれも透明)
            var pick = new byte[n];
            var other = new long[K];    // 色違い k を基準にしたときの、違う画素の数

            static bool Same(Color32 p, Color32 q) => Math.Abs(p.a - q.a) <= CommonDiff &&
                (p.a == 0 && q.a == 0 || Math.Abs(p.r - q.r) <= CommonDiff && Math.Abs(p.g - q.g) <= CommonDiff && Math.Abs(p.b - q.b) <= CommonDiff);

            Parallel.For(0, H, y =>
            {
                for (int i = y * W; i < (y + 1) * W; i++)
                {
                    int o = i * K, best = 0;
                    bool any = false;
                    for (int a = 0; a < K; a++) any |= src[a][i].a > 0;
                    if (!any) continue;
                    for (int a = 0; a < K; a++) near[o + a]++;
                    for (int a = 0; a < K; a++)
                        for (int b = a + 1; b < K; b++)
                            if (Same(src[a][i], src[b][i]))
                            {
                                near[o + a]++;
                                near[o + b]++;
                            }

                    for (int a = 1; a < K; a++) if (near[o + a] > near[o + best]) best = a;
                    pick[i] = (byte)best;
                }
            });
            // 画素ごとに多い色を選ぶだけだと、多くの色違いで記号のある所に、記号の切れ端が点として残る。まわりで選んだ色と同じ色を優先して選び直す
            for (int round = 0; round < CommonRounds; round++)
            {
                var now = pick;
                var next = (byte[])pick.Clone();
                Parallel.For(0, H, y =>
                {
                    for (int x = 0; x < W; x++)
                    {
                        int i = y * W + x, o = i * K;
                        if (near[o + now[i]] == 0 || near[o + now[i]] > K * 0.8f) continue;
                        float best = -1;
                        for (int a = 0; a < K; a++)
                        {
                            bool seen = false; // 同じ色は 1 回だけ調べる
                            for (int b = 0; b < a && !seen; b++) seen = Same(src[a][i], src[b][i]);
                            if (seen || near[o + a] < K * 0.1f) continue;
                            int hit = 0, all = 0;
                            for (int v = Math.Max(0, y - CommonReach); v <= Math.Min(H - 1, y + CommonReach); v += 3)
                                for (int u = Math.Max(0, x - CommonReach); u <= Math.Min(W - 1, x + CommonReach); u += 3, all++)
                                    if (Same(src[a][i], src[now[v * W + u]][v * W + u])) hit++;
                            float score = near[o + a] / (float)K + hit / (float)all * 2;
                            if (score <= best) continue;
                            best = score;
                            next[i] = (byte)a;
                        }
                    }
                });
                pick = next;
            }

            var res = new Color32[n];
            long same = 0, count = 0;
            for (int i = 0; i < n; i++)
            {
                res[i] = src[pick[i]][i];
                if (near[i * K] == 0) continue;
                same += near[i * K + pick[i]];
                count += K;
                for (int a = 0; a < K; a++) other[a] += K - near[i * K + a];
            }

            if (count == 0) return null;
            agree = same / (float)count;
            if (agree < CommonAgree || count - same > other.Min() * CommonGain) return null;
            if (evenIfVariant) return res;
            // どれかの色違いとほとんど同じなら、その色違いを基準にすれば足りる
            var differ = new int[K];
            Parallel.For(0, K, k =>
            {
                for (int i = 0; i < n; i++) if (near[i * K] > 0 && !Same(src[k][i], res[i])) differ[k]++;
            });
            return differ.Min() > count / K * CommonOwn ? res : null;
        }

        /// <summary>手直しの own (色違い特有にする所) の画素。k = 色違い。無ければ null。</summary>
        static bool[] AskedOwn(IList<SVCRetouch> items, int k, int fullW, int fullH, int W, int H)
        {
            bool[] m = null;
            foreach (var r in Retouch.Rects("own", fullW, fullH, items, k))
            {
                m ??= new bool[W * H];
                float kx = W / (float)fullW, ky = H / (float)fullH;
                int x0 = Mathf.Clamp(Mathf.FloorToInt(r.xMin * kx), 0, W - 1), x1 = Mathf.Clamp(Mathf.CeilToInt(r.xMax * kx), x0 + 1, W);
                int y0 = Mathf.Clamp(Mathf.FloorToInt((fullH - r.yMax) * ky), 0, H - 1), y1 = Mathf.Clamp(Mathf.CeilToInt((fullH - r.yMin) * ky), y0 + 1, H);
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++) m[y * W + x] = true;
            }

            return m;
        }

        /// <summary>
        /// 色違い k の違う所を、一続きの違いごとの四角形にする。小さいものはまるごと、大きいものは中心について対称に切る
        /// (上下・左右で反転した絵が、反対側の切れ端とちょうど重なるように)。
        /// </summary>
        static List<RectInt> UnitRects(bool[] diff, int W, int H, int B, int whole)
        {
            var wide = new bool[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    if (!diff[y * W + x]) continue;
                    for (int v = Math.Max(0, y - UnitJoin); v <= Math.Min(H - 1, y + UnitJoin); v++)
                        for (int u = Math.Max(0, x - UnitJoin); u <= Math.Min(W - 1, x + UnitJoin); u++) wide[v * W + u] = true;
                }

            var res = new List<RectInt>();
            var seen = new bool[W * H];
            var stack = new Stack<int>();
            var part = new List<int>();
            for (int i = 0; i < wide.Length; i++)
            {
                if (!wide[i] || seen[i]) continue;
                part.Clear();
                stack.Push(i);
                seen[i] = true;
                int x0 = W, y0 = H, x1 = 0, y1 = 0;
                while (stack.Count > 0)
                {
                    int p = stack.Pop(), x = p % W, y = p / W;
                    part.Add(p);
                    (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x + 1), Math.Max(y1, y + 1));
                    for (int v = Math.Max(0, y - 1); v <= Math.Min(H - 1, y + 1); v++)
                        for (int u = Math.Max(0, x - 1); u <= Math.Min(W - 1, x + 1); u++)
                        {
                            int q = v * W + u;
                            if (!wide[q] || seen[q]) continue;
                            seen[q] = true;
                            stack.Push(q);
                        }
                }

                int w = x1 - x0, h = y1 - y0;
                if (w <= whole && h <= whole)
                {
                    res.Add(new RectInt(x0, y0, w, h));
                    continue;
                }

                int nx = (w + B - 1) / B, ny = (h + B - 1) / B;
                int Cut(int j, int n, int len) => j * 2 <= n ? j * len / n : len - (n - j) * len / n;
                var cx = Enumerable.Range(0, nx + 1).Select(j => Cut(j, nx, w)).ToArray();
                var cy = Enumerable.Range(0, ny + 1).Select(j => Cut(j, ny, h)).ToArray();
                var used = new bool[nx * ny];
                foreach (int p in part)
                {
                    int x = p % W - x0, y = p / W - y0, a = Math.Min(nx - 1, x * nx / w), b = Math.Min(ny - 1, y * ny / h);
                    while (x < cx[a]) a--;
                    while (x >= cx[a + 1]) a++;
                    while (y < cy[b]) b--;
                    while (y >= cy[b + 1]) b++;
                    used[b * nx + a] = true;
                }

                for (int b = 0; b < ny; b++)
                    for (int a = 0; a < nx; a++)
                        if (used[b * nx + a]) res.Add(new RectInt(x0 + cx[a], y0 + cy[b], cx[a + 1] - cx[a], cy[b + 1] - cy[b]));
            }

            return res;
        }

        /// <summary>
        /// 同じ絵をまとめる: units (色違い, 範囲) を、記録する絵 (slots) と、それを描く場所 (places) に分ける。
        /// allow = 範囲を広げて別の絵を置いてよいか (null = いつでもよい)。
        /// pics = 色違いごとの、描く色 (縁をまわりへ合わせたあと)。share = false なら、まとめずに 1 つずつ記録する。
        /// </summary>
        static (List<(int k, RectInt r)> slots, List<OwnPlace> places) ShareUnits(List<(int k, RectInt r)> units, Color32[][] pics, int W, int H, float tol, bool share,
            Func<int, RectInt, bool> allow = null)
        {
            var slots = new List<(int k, RectInt r)>();
            var placed = new Dictionary<(int slot, int turn, RectInt r), long>();
            var bySize = new Dictionary<(int w, int h), List<int>>();
            const int P = 1; // 補間で読む、まわりの 1 画素も比べる
            var turns = new[] { 0, 2, 4, 6 };

            Color32 At(int k, int x, int y) => pics[k][Mathf.Clamp(y, 0, H - 1) * W + Mathf.Clamp(x, 0, W - 1)];

            // 範囲 r の絵と、記録した絵 s を向き t で置いたものとの、色の差の 2 乗和 (はっきり違えば、途中でやめて大きな値)
            long Rough((int k, RectInt r) u, RectInt r, (int k, RectInt r) s, int t)
            {
                int w = r.width, h = r.height;
                long sq = 0, limit = (long)RoughLimit * RoughLimit * (w + 2 * P) * (h + 2 * P);
                for (int j = -P; j < h + P; j++)
                {
                    for (int i = -P; i < w + P; i++)
                    {
                        DiceLayout.Xf(t, w, h, i, j, out int si, out int sj);
                        Color32 a = At(u.k, r.x + i, r.y + j), b = At(s.k, s.r.x + si, s.r.y + sj);
                        if (a.a == 0 && b.a == 0) continue;
                        int dr = a.r - b.r, dg = a.g - b.g, db = a.b - b.b, da = a.a - b.a;
                        sq += dr * dr + dg * dg + db * db + da * da;
                    }

                    if (sq > limit) return long.MaxValue;
                }

                return sq;
            }

            // 見て気づく差 (FLIP)
            float Differs((int k, RectInt r) u, RectInt r, (int k, RectInt r) s, int t)
            {
                int w = r.width, h = r.height, pw = w + 2 * P, ph = h + 2 * P, n = pw * ph;
                var A = new float[n * 4];
                var Q = new float[n * 4];
                for (int j = -P; j < h + P; j++)
                    for (int i = -P; i < w + P; i++)
                    {
                        DiceLayout.Xf(t, w, h, i, j, out int si, out int sj);
                        Color32 a = At(u.k, r.x + i, r.y + j), b = At(s.k, s.r.x + si, s.r.y + sj);
                        int o = ((j + P) * pw + i + P) * 4;
                        float fa = a.a / 65025f, fb = b.a / 65025f;
                        (A[o], A[o + 1], A[o + 2], A[o + 3]) = (a.r * fa, a.g * fa, a.b * fa, a.a / 255f);
                        (Q[o], Q[o + 1], Q[o + 2], Q[o + 3]) = (b.r * fb, b.g * fb, b.b * fb, b.a / 255f);
                    }

                return BlockScore(Flip.Map(A, Q, pw, ph), pw, ph, Math.Max(pw, ph), 1, 1)[0];
            }

            // 大きいものから: あとの小さいものは、範囲を少し広げて大きいものと比べる
            foreach (var u in units.OrderByDescending(u => u.r.width * u.r.height).ThenBy(u => u.k).ThenBy(u => u.r.y).ThenBy(u => u.r.x))
            {
                float best = float.MaxValue;
                (int slot, int turn, RectInt r) hit = (-1, 0, u.r);
                if (share)
                {
                    var tries = new List<(int slot, int turn, RectInt r)>();
                    for (int dh = 0; dh <= UnitSlack; dh++)
                        for (int dw = 0; dw <= UnitSlack; dw++)
                        {
                            if (!bySize.TryGetValue((u.r.width + dw, u.r.height + dh), out var list)) continue;
                            for (int b = 0; b <= dh; b++)
                                for (int a = 0; a <= dw; a++)
                                {
                                    var r = new RectInt(u.r.x - a, u.r.y - b, u.r.width + dw, u.r.height + dh);
                                    if (r.x < 0 || r.y < 0 || r.xMax > W || r.yMax > H || allow != null && (dw > 0 || dh > 0) && !allow(u.k, r)) continue;
                                    foreach (int s in list)
                                        foreach (int t in turns) tries.Add((s, t, r));
                                }
                        }

                    // 粗く比べて近い順に、いくつかだけ細かく比べる
                    var rough = new long[tries.Count];
                    Parallel.For(0, tries.Count, i => rough[i] = Rough(u, tries[i].r, slots[tries[i].slot], tries[i].turn));
                    foreach (int i in Enumerable.Range(0, tries.Count).Where(i => rough[i] < long.MaxValue).OrderBy(i => rough[i]).Take(RoughBest))
                    {
                        float d = rough[i] == 0 ? 0 : Differs(u, tries[i].r, slots[tries[i].slot], tries[i].turn);
                        if (d > tol || d >= best) continue;
                        (best, hit) = (d, tries[i]);
                        if (d <= 0) break;
                    }
                }

                if (hit.slot < 0)
                {
                    hit = (slots.Count, 0, u.r);
                    if (!bySize.TryGetValue((u.r.width, u.r.height), out var list)) bySize[(u.r.width, u.r.height)] = list = new List<int>();
                    list.Add(slots.Count);
                    slots.Add(u);
                }

                placed.TryGetValue(hit, out long mask);
                placed[hit] = mask | 1L << u.k;
            }

            return (slots, placed.Select(p => new OwnPlace { slot = p.Key.slot, turn = p.Key.turn, rect = p.Key.r, mask = p.Value }).ToList());
        }

        internal static int BitCount(long m)
        {
            int n = 0;
            for (; m != 0; m &= m - 1) n++;
            return n;
        }

        static string BaseName(SvcSetData d) => d.sharedBase < d.variantNames.Length ? d.variantNames[d.sharedBase] : SVCLoc.T("共通の絵", "common picture");

        /// <summary>記録する絵と描く場所の、メモリの目安。</summary>
        static double OwnBytes(IEnumerable<RectInt> slots, int places, int gut, int f)
        {
            long Up(int v) => (v + 2 * gut + f - 1) / f * f;
            return slots.Sum(r => Up(r.width) * Up(r.height)) * 16.0 / (f * f) + places * (double)QuadBytes;
        }
    }
}
