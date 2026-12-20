using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    // 画像の最適加工の「描き直し」: ASTC が得意な形 (なめらかでまっすぐな境目、ブロックの中の色が少ない) に描き直す。
    // どれも全部の色違いをまとめて (色違いの数 × RGBA の色) 判定し、全部の色違いで同じ位置・同じ割合で描き直す
    // (形が色違いごとにずれると、インデックスを共有できなくなるため)。元画像との差は増えるが、圧縮のノイズが減る。
    public static partial class SpriteVariantBuilder
    {
        /// <summary>描き直しで使う、全部の色違いの乗算済み RGBA (0〜255)。画素 i・色違い k・成分 c は v[(i * K + k) * 4 + c]。</summary>
        /// <summary>ほぼ不透明とみなす不透明度 (これ以上なら、不透明度を変えずに色だけ描き直してよい)。</summary>
        const int SolidAlpha = 240;

        sealed class JointImage
        {
            public readonly int K, W, H;
            public readonly float[] v;

            public JointImage(Color32[][] src, int w, int h)
            {
                K = src.Length;
                W = w;
                H = h;
                v = new float[w * h * K * 4];
                for (int k = 0; k < K; k++)
                {
                    var px = src[k];
                    for (int i = 0; i < w * h; i++)
                    {
                        var c = px[i];
                        float a = c.a / 255f;
                        int o = (i * K + k) * 4;
                        v[o] = c.r * a;
                        v[o + 1] = c.g * a;
                        v[o + 2] = c.b * a;
                        v[o + 3] = c.a;
                    }
                }
            }

            /// <summary>2 画素の色の差 (色違いごとの RGBA の距離の、色違いの中で一番大きいもの)。</summary>
            public float Dist(int p, int q)
            {
                float m = 0;
                for (int k = 0; k < K; k++)
                {
                    int a = (p * K + k) * 4, b = (q * K + k) * 4;
                    float d0 = v[a] - v[b], d1 = v[a + 1] - v[b + 1], d2 = v[a + 2] - v[b + 2], d3 = v[a + 3] - v[b + 3];
                    m = Math.Max(m, d0 * d0 + d1 * d1 + d2 * d2 + d3 * d3);
                }

                return Mathf.Sqrt(m);
            }

            /// <summary>どの色違いでもほぼ不透明か (SolidAlpha 以上。書き出しで不透明度が 250 前後になっている画像もあるため)。</summary>
            public bool Opaque(int p)
            {
                for (int k = 0; k < K; k++)
                    if (v[(p * K + k) * 4 + 3] < SolidAlpha - 0.5f) return false;
                return true;
            }

            public bool AnyVisible(int p)
            {
                for (int k = 0; k < K; k++)
                    if (v[(p * K + k) * 4 + 3] > 0.5f) return true;
                return false;
            }
        }

        /// <summary>
        /// 描き直しの強さ (最適加工度 0〜1) から決まるしきい値 (乗算済み RGBA の 0〜255 での距離)。
        /// </summary>
        static float ReshapeSimilar(float s) => 10f + 10f * s;         // 同じ塊とみなす色の差
        static float ReshapeProtect(float s) => 90f - 40f * s;         // 全部の色違いでこれ以上まわりと違う小さな形は残す (目のハイライト・線の点など)

        /// <summary>
        /// 似た色 (ReshapeSimilar 以下) でつながった塊 (8 近傍)。戻り値 = 画素ごとの塊の代表、size = 塊の画素数 (代表の位置)。
        /// </summary>
        static int[] SimilarClumps(JointImage img, float sim, out int[] size)
        {
            int w = img.W, h = img.H, n = w * h;
            var parent = new int[n];
            for (int i = 0; i < n; i++) parent[i] = i;
            int Find(int x)
            {
                while (parent[x] != x)
                {
                    parent[x] = parent[parent[x]];
                    x = parent[x];
                }

                return x;
            }

            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    if (!img.AnyVisible(p)) continue;
                    // 右・下・右下・左下 (8 近傍を 1 回ずつ)
                    for (int d = 0; d < 4; d++)
                    {
                        int qx = x + (d == 0 ? 1 : d == 1 ? 0 : d == 2 ? 1 : -1), qy = y + (d == 0 ? 0 : 1);
                        if (qx < 0 || qx >= w || qy >= h) continue;
                        int q = qy * w + qx;
                        if (!img.AnyVisible(q) || img.Dist(p, q) > sim) continue;
                        int a = Find(p), b = Find(q);
                        if (a != b) parent[a] = b;
                    }
                }

            var root = new int[n];
            size = new int[n];
            for (int i = 0; i < n; i++)
            {
                root[i] = Find(i);
                size[root[i]]++;
            }

            return root;
        }

        /// <summary>
        /// 孤立した小さな点・ブロックの中の小さな色の塊を、まわりの色に置き換える。
        /// - 塊: 似た色でつながった画素の集まり (全部の色違いで判定)。maxDot 画素以下を「点」とする (1px の線の一部は線としてつながるので点にならない)
        /// - まわり (塊の外側 1 画素の輪) の半分以上が大きな塊 (6 画素以上) に属すること (ディザ・細かい質感は、まわりも点ばかりなので残る)
        /// - 2 色の境目のなじみ (まわりの 2 色の間に乗る色) は残す
        /// - 全部の色違いで、まわりのどの画素とも ReshapeProtect 以上違う点は、意図した形 (目のハイライトなど) として残す
        /// - 塗る色は、まわりの画素の中で、ほかのまわりの画素に一番近い色 (= まわりの代表の色)。全部の色違いで同じ位置の色を使う
        /// blockSize が 0 より大きければ、そのブロック (作業用の画像の原点から) の中に色の塊が 3 つ以上あるときだけ、blockDot 画素までの塊も点とみなす。
        /// 不透明でない画素は、allowAlpha でなければ触らない。戻り値 = 塗った画素の数。
        /// </summary>
        internal static int ReshapeDots(Color32[][] src, int w, int h, float s, int maxDot, int blockSize, int blockDot, bool allowAlpha)
        {
            if (s <= 0 || w < 3 || h < 3) return 0;
            var img = new JointImage(src, w, h);
            float sim = ReshapeSimilar(s), protect = ReshapeProtect(s);
            var root = SimilarClumps(img, sim, out var size);
            int n = w * h;

            // ブロックの中の色の塊の数 (blockSize > 0)
            HashSet<int>[] blockClumps = null;
            int bw = 0;
            if (blockSize > 0)
            {
                bw = (w + blockSize - 1) / blockSize;
                int bh = (h + blockSize - 1) / blockSize;
                blockClumps = new HashSet<int>[bw * bh];
                for (int i = 0; i < blockClumps.Length; i++) blockClumps[i] = new HashSet<int>();
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        if (img.AnyVisible(y * w + x)) blockClumps[(y / blockSize) * bw + x / blockSize].Add(root[y * w + x]);
            }

            // 塊ごとの画素
            var members = new Dictionary<int, List<int>>();
            int limit = Math.Max(maxDot, blockSize > 0 ? blockDot : 0);
            for (int i = 0; i < n; i++)
            {
                if (!img.AnyVisible(i) || size[root[i]] > limit) continue;
                if (!members.TryGetValue(root[i], out var list)) members[root[i]] = list = new List<int>();
                list.Add(i);
            }

            var fills = new List<(int[] px, int from)>();
            foreach (var kv in members)
            {
                var px = kv.Value;
                int sz = px.Count;
                if (sz > maxDot)
                {
                    // ブロックの中の色の塊が 3 つ以上あるときだけ
                    bool busy = false;
                    foreach (int p in px)
                        busy |= blockClumps != null && blockClumps[(p / w / blockSize) * bw + (p % w) / blockSize].Count >= 3;
                    if (!busy) continue;
                }

                // まわりの輪
                var ring = new HashSet<int>();
                bool edgeOfImage = false, alphaOk = true;
                foreach (int p in px)
                {
                    int x = p % w, y = p / w;
                    if (!allowAlpha && !img.Opaque(p)) alphaOk = false;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int qx = x + dx, qy = y + dy;
                            if (qx < 0 || qy < 0 || qx >= w || qy >= h)
                            {
                                edgeOfImage = true;
                                continue;
                            }

                            int q = qy * w + qx;
                            if (root[q] != kv.Key) ring.Add(q);
                        }
                }

                if (edgeOfImage || !alphaOk || ring.Count < 3) continue;
                if (!allowAlpha && ring.Any(q => !img.Opaque(q))) continue;
                // ディザ・細かい質感は残す: まわりの半分以上が大きな塊
                if (ring.Count(q => size[root[q]] >= 6) * 2 < ring.Count) continue;
                int p0 = px[0];
                // 意図した形は残す: 全部の色違いで、まわりのどの画素とも大きく違う
                bool strong = true;
                for (int k = 0; k < img.K && strong; k++)
                {
                    float minD = float.MaxValue;
                    foreach (int q in ring)
                    {
                        int a = (p0 * img.K + k) * 4, b = (q * img.K + k) * 4;
                        float d0 = img.v[a] - img.v[b], d1 = img.v[a + 1] - img.v[b + 1], d2 = img.v[a + 2] - img.v[b + 2], d3 = img.v[a + 3] - img.v[b + 3];
                        minD = Math.Min(minD, Mathf.Sqrt(d0 * d0 + d1 * d1 + d2 * d2 + d3 * d3));
                    }

                    strong = minD >= protect;
                }

                if (strong) continue;
                // 2 色の境目のなじみは残す: まわりのどれか 2 画素の色の間に乗る
                var rl = ring.ToArray();
                bool between = false;
                for (int a = 0; a < rl.Length && !between; a++)
                    for (int b = a + 1; b < rl.Length && !between; b++)
                        between = OnSegment(img, p0, rl[a], rl[b], sim);
                if (between) continue;
                // まわりの代表の色: ほかのまわりの画素への差の和が一番小さい画素
                int from = -1;
                float best = float.MaxValue;
                foreach (int q in rl)
                {
                    float sum = 0;
                    foreach (int r in rl) sum += img.Dist(q, r);
                    if (sum < best)
                    {
                        best = sum;
                        from = q;
                    }
                }

                if (from >= 0) fills.Add((px.ToArray(), from));
            }

            int changed = 0;
            var orig = src.Select(a => (Color32[])a.Clone()).ToArray();
            foreach (var (px, from) in fills)
                foreach (int p in px)
                {
                    for (int k = 0; k < src.Length; k++)
                    {
                        var c = orig[k][from];
                        // 不透明度は変えない (allowAlpha のときだけ、まわりの不透明度にそろえる)
                        src[k][p] = allowAlpha ? c : new Color32(c.r, c.g, c.b, orig[k][p].a);
                    }

                    changed++;
                }

            return changed;
        }

        /// <summary>p の色が、a と b の色を結ぶ線分の近く (全部の色違いで tol 以内、両端からは離れた所) にあるか。</summary>
        static bool OnSegment(JointImage img, int p, int a, int b, float tol)
        {
            int K = img.K;
            var v = img.v;
            // 全部の色違いをまとめた 1 本の線分に乗るか (同じ割合 t で)
            double uu = 0, uv = 0;
            for (int j = 0; j < K * 4; j++)
            {
                float u = v[b * K * 4 + j] - v[a * K * 4 + j], q = v[p * K * 4 + j] - v[a * K * 4 + j];
                uu += u * u;
                uv += u * q;
            }

            if (uu < tol * tol) return false;
            double t = uv / uu;
            if (t < 0.1 || t > 0.9) return false;
            for (int k = 0; k < K; k++)
            {
                double e = 0;
                for (int c = 0; c < 4; c++)
                {
                    int j = k * 4 + c;
                    double r = v[p * K * 4 + j] - (v[a * K * 4 + j] + t * (v[b * K * 4 + j] - v[a * K * 4 + j]));
                    e += r * r;
                }

                if (e > tol * tol) return false;
            }

            return true;
        }

        /// <summary>p の色を、a と b の色を結ぶ線分 (全部の色違いで同じ割合) に当てはめた割合 t (0〜1)。r = 線分からの距離 (色違いの中で一番大きいもの)。</summary>
        static float SegmentFit(JointImage img, int p, int a, int b, out float r)
        {
            int K = img.K, D = K * 4;
            var v = img.v;
            double uu = 0, uv = 0;
            for (int j = 0; j < D; j++)
            {
                float e = v[b * D + j] - v[a * D + j];
                uu += e * e;
                uv += e * (v[p * D + j] - v[a * D + j]);
            }

            float t = uu < 1 ? 0 : Mathf.Clamp01((float)(uv / uu));
            double m = 0;
            for (int k = 0; k < K; k++)
            {
                double e2 = 0;
                for (int c = 0; c < 4; c++)
                {
                    int j = k * 4 + c;
                    double d = v[p * D + j] - (v[a * D + j] + t * (v[b * D + j] - v[a * D + j]));
                    e2 += d * d;
                }

                m = Math.Max(m, e2);
            }

            r = (float)Math.Sqrt(m);
            return t;
        }

        /// <summary>
        /// L0 勾配最小化の領域融合 (Nguyen & Brown, "Fast and Effective L0 Gradient Minimization by Region Fusion", ICCV 2015)。
        /// 画像を、ほぼ同じ色の塊 (区分的に一定な領域) に分ける。全部の色違いの乗算済み RGBA (0〜1) をまとめた 1 つの色で比べるので、
        /// 分け方は全部の色違いで同じになる。となりの塊 i・j は、w_i w_j |Y_i − Y_j|² ≤ β c_ij (w_i + w_j) のとき 1 つにする
        /// (w = 画素数、Y = 平均の色、c = 接している辺の数)。β は 0 から lambda まで少しずつ上げる。
        /// 戻り値 = 画素ごとの塊の番号、size = 塊の画素数 (番号の位置)。
        /// </summary>
        static int[] L0RegionFusion(JointImage img, float lambda, out int[] size)
        {
            int w = img.W, h = img.H, n = w * h, D = img.K * 4;
            var Y = new float[n * D];
            for (int i = 0; i < n * D; i++) Y[i] = img.v[i] / 255f;
            var wt = new int[n];
            var parent = new int[n];
            var alive = new bool[n];
            var nb = new List<int>[n];
            var cn = new List<int>[n];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    wt[p] = 1;
                    parent[p] = p;
                    alive[p] = true;
                    nb[p] = new List<int>(4);
                    cn[p] = new List<int>(4);
                    if (x > 0) Link(p, p - 1);
                    if (x < w - 1) Link(p, p + 1);
                    if (y > 0) Link(p, p - w);
                    if (y < h - 1) Link(p, p + w);
                }

            void Link(int a, int b)
            {
                nb[a].Add(b);
                cn[a].Add(1);
            }

            const int Iter = 60;
            var order = new List<int>(n);
            for (int i = 0; i < n; i++) order.Add(i);
            for (int it = 0; it <= Iter; it++)
            {
                float beta = Mathf.Pow(it / (float)Iter, 2.2f) * lambda;
                foreach (int i in order)
                {
                    if (!alive[i]) continue;
                    for (int q = 0; q < nb[i].Count; q++)
                    {
                        int j = nb[i][q];
                        double d = 0;
                        int oi = i * D, oj = j * D;
                        for (int c = 0; c < D; c++)
                        {
                            float e = Y[oi + c] - Y[oj + c];
                            d += e * e;
                        }

                        if ((double)wt[i] * wt[j] * d > beta * cn[i][q] * (double)(wt[i] + wt[j])) continue;
                        // j を i にまとめる
                        float a = wt[i] / (float)(wt[i] + wt[j]);
                        for (int c = 0; c < D; c++) Y[oi + c] = Y[oi + c] * a + Y[oj + c] * (1 - a);
                        wt[i] += wt[j];
                        alive[j] = false;
                        parent[j] = i;
                        nb[i].RemoveAt(q);
                        cn[i].RemoveAt(q);
                        q--;
                        for (int r = 0; r < nb[j].Count; r++)
                        {
                            int k = nb[j][r];
                            if (k == i) continue;
                            int cjk = cn[j][r];
                            // k の側: j → i
                            int kj = nb[k].IndexOf(j), ki = nb[k].IndexOf(i);
                            if (ki >= 0)
                            {
                                cn[k][ki] += cjk;
                                nb[k].RemoveAt(kj);
                                cn[k].RemoveAt(kj);
                            }
                            else nb[k][kj] = i;

                            // i の側
                            int ik = nb[i].IndexOf(k);
                            if (ik >= 0) cn[i][ik] += cjk;
                            else
                            {
                                nb[i].Add(k);
                                cn[i].Add(cjk);
                            }
                        }

                        nb[j] = null;
                        cn[j] = null;
                    }
                }

                order.RemoveAll(i => !alive[i]);
            }

            var root = new int[n];
            size = new int[n];
            for (int i = 0; i < n; i++)
            {
                int r = i;
                while (parent[r] != r) r = parent[r];
                root[i] = r;
                size[r]++;
            }

            return root;
        }

        /// <summary>
        /// 線・色の境目を描き直す: まわりのノイズ・にじみ・階段状のガタつきを除き、なめらかな境目をアンチエイリアスして描く。
        /// 1. L0 勾配最小化 (領域融合) で、画像をほぼ同じ色の塊に分ける (全部の色違いで同じ分け方)。小さな塊 (10 画素未満) はノイズ・にじみ・中間色とみなす
        /// 2. 境目の近くの画素ごとに、7 × 7 の範囲に大きな塊がちょうど 2 つ (A・B) あり、色の差が大きいときだけ描き直す。
        ///    「B らしさ」(A の画素 = 0、B の画素 = 1、小さな塊の画素 = A と B を結ぶ線分への投影) をガウス (σ = 0.5〜0.7) でならし、
        ///    0.5 の等高線までの距離 (= (f − 0.5) / |∇f|) から、画素が B に覆われる割合を求める (なめらかにした境目を、面積でアンチエイリアス)
        /// 3. 色 = A の近くの色 + (B の近くの色 − A の近くの色) × 覆われる割合。A・B の色はその画素の近くの画素の平均なので、陰影は残る
        /// 大きな塊の画素の「B らしさ」は 0.5 までしか変えない (境目をなめらかにしても、角・細い線が欠けない)。
        /// 3 つ以上の塊が接する所・色の差が小さい所 (グラデーション) は変えない。
        /// allowAlpha なら透明との境目も描き直す (もともと透明な画素は透明のまま)。戻り値 = 変えた画素の数。
        /// </summary>
        // 8 方向 (時計回り)
        static readonly int[] Dx8 = { 1, 1, 0, -1, -1, -1, 0, 1 };
        static readonly int[] Dy8 = { 0, 1, 1, 1, 0, -1, -1, -1 };

        internal static int ReshapeEdges(Color32[][] src, int w, int h, float s, bool allowAlpha)
        {
            if (s <= 0 || w < 7 || h < 7) return 0;
            var img = new JointImage(src, w, h);
            int K = img.K, D = K * 4, n = w * h;
            var v = img.v;
            // L0 の強さは色違いの数に比例させる (色の差の 2 乗は色違いの数だけ足される)
            var root = L0RegionFusion(img, K * (0.004f + 0.012f * s), out var size);
            const int BigClump = 10;
            const float EdgeT = 40f;
            float sigma = 0.5f + 0.4f * Mathf.Clamp01(s * 2f);
            var gk = new float[25];
            {
                int j = 0;
                float sum = 0;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                        sum += gk[j++] = Mathf.Exp(-(dx * dx + dy * dy) / (2f * sigma * sigma));
                for (int i = 0; i < 25; i++) gk[i] /= sum;
            }

            bool Big(int p) => size[root[p]] >= BigClump;
            bool Usable(int p) => allowAlpha || img.Opaque(p);

            var outV = new float[n * D];
            var done = new bool[n];

            // 小さな塊の画素の見分け: となり (3 × 3) の大きな塊の色の間 (線分の近く) にあれば「つなぎの画素」(中間色・にじみ・ノイズ)、
            // そうでなければ「描き込み」(細い線・模様など。描き直さない)。つなぎの画素は、近い 2 つの塊への割合 (ta, tb) を持つ
            const float FitT = 36f;
            var linkA = new int[n];
            var linkB = new int[n];
            var linkT = new float[n];
            var feature = new bool[n];
            System.Threading.Tasks.Parallel.For(1, h - 1, y =>
            {
                var gs = new List<int>(9);
                var gp = new List<int>(9);
                for (int x = 1; x < w - 1; x++)
                {
                    int p = y * w + x;
                    linkA[p] = linkB[p] = -1;
                    if (Big(p) || !img.AnyVisible(p)) continue;
                    gs.Clear();
                    gp.Clear();
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int q = p + dy * w + dx;
                            if (!Big(q) || gs.Contains(root[q])) continue;
                            gs.Add(root[q]);
                            gp.Add(q);
                        }

                    float best = float.MaxValue;
                    for (int a = 0; a < gs.Count; a++)
                    {
                        // 1 つの塊の色に近い (ノイズ)
                        float d1 = img.Dist(p, gp[a]);
                        if (d1 < best)
                        {
                            best = d1;
                            linkA[p] = gs[a];
                            linkB[p] = -1;
                            linkT[p] = 0;
                        }

                        for (int b = a + 1; b < gs.Count; b++)
                        {
                            float t = SegmentFit(img, p, gp[a], gp[b], out float r);
                            if (r < best)
                            {
                                best = r;
                                linkA[p] = gs[a];
                                linkB[p] = gs[b];
                                linkT[p] = t;
                            }
                        }
                    }

                    if (gs.Count == 0 || best > FitT) feature[p] = true;
                }
            });

            System.Threading.Tasks.Parallel.For(3, h - 3, y =>
            {
                const int MaxSlot = 4;
                // 窓の中の大きな塊を、色の近いものどうし 1 つの「面」にまとめる (グラデーションで分かれた塊を同じ面とみなす)
                var gid = new int[16];
                var gslot = new int[16];
                var rep = new int[MaxSlot];
                var col = new double[MaxSlot, D];
                var cnt = new int[MaxSlot];
                var u = new float[MaxSlot, 49];
                var cov = new float[MaxSlot];
                int nIds = 0;
                int SlotOf(int g)
                {
                    int i = Array.IndexOf(gid, g, 0, nIds);
                    return i >= 0 ? gslot[i] : -1;
                }
                for (int x = 3; x < w - 3; x++)
                {
                    int p = y * w + x;
                    if (!img.AnyVisible(p) || !Usable(p) || feature[p]) continue;
                    // 7 × 7 の大きな塊 (面にまとめて 4 つまで)。中心の 5 × 5 に描き込みの画素があれば描き直さない
                    int ng = 0;
                    nIds = 0;
                    bool ok = true;
                    for (int dy = -3; dy <= 3 && ok; dy++)
                        for (int dx = -3; dx <= 3; dx++)
                        {
                            int q = p + dy * w + dx;
                            if (!Usable(q) || (feature[q] && Math.Abs(dx) <= 2 && Math.Abs(dy) <= 2))
                            {
                                ok = false;
                                break;
                            }

                            if (!Big(q)) continue;
                            int g = root[q];
                            if (Array.IndexOf(gid, g, 0, nIds) >= 0) continue;
                            if (nIds == gid.Length)
                            {
                                ok = false;
                                break;
                            }

                            int sl = -1;
                            for (int a = 0; a < ng && sl < 0; a++)
                                if (img.Dist(q, rep[a]) < EdgeT * 0.6f) sl = a;
                            if (sl < 0)
                            {
                                if (ng == MaxSlot)
                                {
                                    ok = false;
                                    break;
                                }

                                sl = ng;
                                rep[ng++] = q;
                            }

                            gid[nIds] = g;
                            gslot[nIds++] = sl;
                        }

                    if (!ok || ng == 0) continue;
                    // 塊の近くの色 (7 × 7 の中のその塊の画素の平均。陰影を残す)
                    for (int g = 0; g < ng; g++)
                    {
                        cnt[g] = 0;
                        for (int c = 0; c < D; c++) col[g, c] = 0;
                    }

                    for (int dy = -3; dy <= 3; dy++)
                        for (int dx = -3; dx <= 3; dx++)
                        {
                            int q = p + dy * w + dx;
                            int g = Big(q) ? SlotOf(root[q]) : -1;
                            int j = (dy + 3) * 7 + dx + 3;
                            for (int a = 0; a < ng; a++) u[a, j] = 0;
                            if (g >= 0)
                            {
                                u[g, j] = 1;
                                // 近い画素ほど重く (2 画素以内を 4 倍)
                                int wgt = Math.Abs(dx) <= 2 && Math.Abs(dy) <= 2 ? 4 : 1;
                                cnt[g] += wgt;
                                for (int c = 0; c < D; c++) col[g, c] += v[q * D + c] * wgt;
                                continue;
                            }

                            if (feature[q]) continue; // 窓の外側の描き込み: どの塊にも数えない
                            int ia = linkA[q] >= 0 ? SlotOf(linkA[q]) : -1;
                            int ib = linkB[q] >= 0 ? SlotOf(linkB[q]) : -1;
                            float t = linkT[q];
                            if (ia >= 0 && ia == ib) u[ia, j] += 1;
                            else
                            {
                                if (ia >= 0) u[ia, j] += ib >= 0 ? 1 - t : 1;
                                if (ib >= 0) u[ib, j] += t;
                            }
                        }

                    for (int g = 0; g < ng; g++)
                        for (int c = 0; c < D; c++) col[g, c] /= Math.Max(1, cnt[g]);

                    // 色の差が小さい境目 (グラデーションの途中など) は描き直さない
                    float contrast = 0;
                    for (int a = 0; a < ng; a++)
                        for (int b = a + 1; b < ng; b++)
                            for (int k = 0; k < K; k++)
                            {
                                double ck = 0;
                                for (int c = 0; c < 4; c++)
                                {
                                    double e = col[b, k * 4 + c] - col[a, k * 4 + c];
                                    ck += e * e;
                                }

                                contrast = Math.Max(contrast, (float)Math.Sqrt(ck));
                            }

                    bool noisyPixel = !Big(p);
                    if (ng == 1 && !noisyPixel) continue;
                    if (ng >= 2 && contrast < EdgeT) continue;

                    // 塊ごとに、ならした「その塊らしさ」の 0.5 の等高線から、画素が覆われる割合を求める
                    float sum = 0;
                    int own = Big(p) ? SlotOf(root[p]) : -1;
                    for (int g = 0; g < ng; g++)
                    {
                        float F(int cx, int cy)
                        {
                            float f = 0;
                            int j = 0;
                            for (int dy = -2; dy <= 2; dy++)
                                for (int dx = -2; dx <= 2; dx++)
                                    f += gk[j++] * u[g, (cy + dy + 3) * 7 + cx + dx + 3];
                            return f;
                        }

                        float f0 = F(0, 0);
                        float gx = (F(1, 0) - F(-1, 0)) * 0.5f, gy = (F(0, 1) - F(0, -1)) * 0.5f;
                        float grad = Mathf.Sqrt(gx * gx + gy * gy);
                        float c0 = grad < 1e-4f ? (f0 >= 0.5f ? 1 : 0) : Mathf.Clamp01((f0 - 0.5f) / grad + 0.5f);
                        cov[g] = c0;
                    }

                    // 大きな塊の画素は、自分の塊の割合を 0.5 より下げない (角・細い線を欠かさない)。
                    // ただし、輪郭から 1 画素飛び出した凸凹 (まわり 8 画素のうち同じ面が片側にだけ 3 つ以下) は消してよい。
                    // 同じ面が反対側どうしにもある画素 (細い線の途中) は凸凹ではない
                    bool bump = false;
                    if (own >= 0)
                    {
                        int sameN = 0, dirs = 0;
                        for (int d = 0; d < 8; d++)
                            if (u[own, (Dy8[d] + 3) * 7 + Dx8[d] + 3] >= 1f)
                            {
                                sameN++;
                                dirs |= 1 << d;
                            }

                        bump = sameN >= 1 && sameN <= 3;
                        for (int a = 0; a < 8 && bump; a++)
                            for (int b = a + 1; b < 8 && bump; b++)
                                if ((dirs >> a & 1) != 0 && (dirs >> b & 1) != 0 && Math.Min(b - a, 8 - (b - a)) >= 3) bump = false;
                    }

                    if (own >= 0 && !bump)
                    {
                        float others = 0;
                        for (int g = 0; g < ng; g++)
                            if (g != own) others += cov[g];
                        cov[own] = Math.Max(cov[own], others);
                    }

                    for (int g = 0; g < ng; g++) sum += cov[g];
                    if (sum < 1e-4f) continue;
                    for (int c = 0; c < D; c++)
                    {
                        double o = 0;
                        for (int g = 0; g < ng; g++) o += col[g, c] * cov[g];
                        outV[p * D + c] = (float)(o / sum);
                    }

                    done[p] = true;
                }
            });
            int changed = 0;
            for (int p = 0; p < n; p++)
            {
                if (!done[p]) continue;
                bool any = false;
                for (int k = 0; k < K; k++)
                {
                    int o = p * D + k * 4;
                    var old = src[k][p];
                    // もともと透明な画素は透明のまま (メッシュ・輪郭の外に色を出さない)
                    float a = old.a == 0 ? 0 : Mathf.Clamp(outV[o + 3], 1f, 255f);
                    if (!allowAlpha) a = old.a;
                    if (a <= 0) continue;
                    float inv = 255f / Mathf.Max(1f, outV[o + 3]); // 乗算済み → そのままの色
                    var c = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(outV[o] * inv), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(outV[o + 1] * inv), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(outV[o + 2] * inv), 0, 255), (byte)Mathf.RoundToInt(a));
                    if (c.r != old.r || c.g != old.g || c.b != old.b || c.a != old.a) any = true;
                    src[k][p] = c;
                }

                if (any) changed++;
            }

            return changed;
        }
    }
}
