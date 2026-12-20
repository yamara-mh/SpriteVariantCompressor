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

        /// <summary>
        /// 2 色の境目のガタつき (階段状・ジグザグ) を、なめらかな線とみなしてアンチエイリアスした中間色で描き直す。
        /// 境目の近くの画素ごとに 5 × 5 の窓を見て、
        /// - 窓の色が 2 色 (A・B) とその間の色だけでできていて (全部の色違いで、A と B を結ぶ線分から離れた画素が無い)、
        /// - A 側・B 側がどちらも 6 画素以上ある (1px の線・小さな点は対象にしない)
        /// ときだけ、窓の中の「B らしさ」(0〜1、全部の色違いをまとめて線分に投影) をガウスでぼかしてから、幅 1 画素の傾きで
        /// 0〜1 に戻す (= 境目をなめらかにしてから描き直す)。色は A + (B − A) × 新しい B らしさ (全部の色違いで同じ割合)。
        /// 3 色が接する所・模様・グラデーションは窓が 2 色にならないので変わらない。
        /// allowAlpha なら透明との境目 (シルエット) も同じように描き直す (もともと透明な画素は透明のまま)。
        /// 戻り値 = 変えた画素の数。
        /// </summary>
        internal static int ReshapeEdges(Color32[][] src, int w, int h, float s, bool allowAlpha)
        {
            if (s <= 0 || w < 5 || h < 5) return 0;
            var img = new JointImage(src, w, h);
            int K = img.K, D = K * 4, n = w * h;
            var v = img.v;
            const float EdgeT = 40f;
            float fitT = 18f + 10f * s;
            float sigma = 0.5f + 0.5f * s;
            float gain = sigma * Mathf.Sqrt(2f * Mathf.PI); // ぼかした境目の傾き (中心で 1 / (σ√2π)) を 1 画素あたり 1 に戻す
            var gw = new float[25];
            {
                int j = 0;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                        gw[j++] = Mathf.Exp(-(dx * dx + dy * dy) / (2f * sigma * sigma));
            }

            bool Usable(int p) => allowAlpha || img.Opaque(p);

            // 境目の近く (となりとの差が EdgeT 以上の画素から 2 画素以内)
            var edge = new bool[n];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    if ((x + 1 < w && img.Dist(p, p + 1) >= EdgeT) || (y + 1 < h && img.Dist(p, p + w) >= EdgeT))
                    {
                        for (int dy = -2; dy <= 3; dy++)
                            for (int dx = -2; dx <= 3; dx++)
                            {
                                int qx = x + dx, qy = y + dy;
                                if (qx >= 0 && qy >= 0 && qx < w && qy < h) edge[qy * w + qx] = true;
                            }
                    }
                }

            var outV = new float[n * D];
            var done = new bool[n];
            System.Threading.Tasks.Parallel.For(2, h - 2, y =>
            {
                var win = new int[25];
                var t = new float[25];
                var A = new double[D];
                var B = new double[D];
                for (int x = 2; x < w - 2; x++)
                {
                    int p = y * w + x;
                    if (!edge[p] || !img.AnyVisible(p) || !Usable(p)) continue;
                    bool ok = true;
                    int j = 0;
                    for (int dy = -2; dy <= 2 && ok; dy++)
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int q = p + dy * w + dx;
                            if (!Usable(q))
                            {
                                ok = false;
                                break;
                            }

                            win[j++] = q;
                        }

                    if (!ok) continue;
                    // A = 窓の平均から一番遠い画素、B = A から一番遠い画素
                    var mean = new double[D];
                    foreach (int q in win)
                        for (int c = 0; c < D; c++) mean[c] += v[q * D + c] / 25.0;
                    int ia = Farthest(win, mean), ib;
                    for (int c = 0; c < D; c++) A[c] = v[ia * D + c];
                    ib = Farthest(win, A);
                    for (int c = 0; c < D; c++) B[c] = v[ib * D + c];
                    // 2 回: 端の色を、それぞれの側の画素の平均にして求め直す
                    for (int it = 0; it < 2 && ok; it++)
                    {
                        if (!Project(win, A, B, t, fitT, out _)) ok = false;
                        if (!ok) break;
                        var nA = new double[D];
                        var nB = new double[D];
                        int na = 0, nb = 0;
                        for (int i = 0; i < 25; i++)
                        {
                            if (t[i] < 0.25f)
                            {
                                na++;
                                for (int c = 0; c < D; c++) nA[c] += v[win[i] * D + c];
                            }
                            else if (t[i] > 0.75f)
                            {
                                nb++;
                                for (int c = 0; c < D; c++) nB[c] += v[win[i] * D + c];
                            }
                        }

                        if (na < 5 || nb < 5)
                        {
                            ok = false;
                            break;
                        }

                        for (int c = 0; c < D; c++)
                        {
                            A[c] = nA[c] / na;
                            B[c] = nB[c] / nb;
                        }
                    }

                    if (!ok) continue;
                    if (!Project(win, A, B, t, fitT, out float contrast) || contrast < EdgeT) continue;
                    // 両側が 6 画素以上 (1px の線・小さな点は対象にしない)
                    int sa = 0, sb = 0;
                    for (int i = 0; i < 25; i++)
                        if (t[i] < 0.5f) sa++;
                        else sb++;
                    // 細い線・小さな点の近くは残す: 窓の中心を通る縦・横・斜めの 5 画素で、B らしさが山・谷になっていれば (両端より 0.4 以上高い・低い所がある)
                    if (Ridge(t)) continue;

                    if (sa < 6 || sb < 6) continue;
                    double num = 0, den = 0;
                    for (int i = 0; i < 25; i++)
                    {
                        num += gw[i] * Mathf.Clamp01(t[i]);
                        den += gw[i];
                    }

                    float tn = Mathf.Clamp01(((float)(num / den) - 0.5f) * gain + 0.5f);
                    for (int c = 0; c < D; c++) outV[p * D + c] = (float)(A[c] + (B[c] - A[c]) * tn);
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

            bool Ridge(float[] tw)
            {
                // 窓は 5 × 5 (行ごと)。縦・横・斜め 2 本
                for (int d = 0; d < 4; d++)
                {
                    float a0 = 0, a4 = 0, mx = float.MinValue, mn = float.MaxValue;
                    for (int i = 0; i < 5; i++)
                    {
                        int r = d == 0 ? 2 : i, c = d == 1 ? 2 : d == 3 ? 4 - i : i;
                        float tv = Mathf.Clamp01(tw[r * 5 + c]);
                        if (i == 0) a0 = tv;
                        else if (i == 4) a4 = tv;
                        else
                        {
                            mx = Math.Max(mx, tv);
                            mn = Math.Min(mn, tv);
                        }
                    }

                    if (mx - a0 > 0.4f && mx - a4 > 0.4f) return true;
                    if (a0 - mn > 0.4f && a4 - mn > 0.4f) return true;
                }

                return false;
            }

            int Farthest(int[] wnd, double[] from)
            {
                int best = wnd[0];
                double bd = -1;
                foreach (int q in wnd)
                {
                    double d = 0;
                    for (int c = 0; c < D; c++)
                    {
                        double e = v[q * D + c] - from[c];
                        d += e * e;
                    }

                    if (d > bd)
                    {
                        bd = d;
                        best = q;
                    }
                }

                return best;
            }

            // 窓の画素を A → B の線分に投影 (全部の色違いをまとめて)。線分から fitT より離れた画素があれば false。contrast = 色違いの中で一番大きい |B − A|
            bool Project(int[] wnd, double[] a, double[] b, float[] tOut, float tol, out float contrast)
            {
                double uu = 0;
                contrast = 0;
                for (int k = 0; k < K; k++)
                {
                    double ck = 0;
                    for (int c = 0; c < 4; c++)
                    {
                        double u = b[k * 4 + c] - a[k * 4 + c];
                        ck += u * u;
                    }

                    uu += ck;
                    contrast = Math.Max(contrast, (float)Math.Sqrt(ck));
                }

                if (uu < 1) return false;
                for (int i = 0; i < wnd.Length; i++)
                {
                    int q = wnd[i];
                    double uv = 0;
                    for (int c = 0; c < D; c++) uv += (b[c] - a[c]) * (v[q * D + c] - a[c]);
                    double tt = uv / uu;
                    tOut[i] = (float)tt;
                    double tc = Math.Max(0, Math.Min(1, tt));
                    for (int k = 0; k < K; k++)
                    {
                        double e = 0;
                        for (int c = 0; c < 4; c++)
                        {
                            int m = k * 4 + c;
                            double r = v[q * D + m] - (a[m] + tc * (b[m] - a[m]));
                            e += r * r;
                        }

                        if (e > tol * tol) return false;
                    }
                }

                return true;
            }
        }
    }
}
