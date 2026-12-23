using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SpriteVariantCompressor.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    // 画像の加工・インデックスの ASTC のブロックの置き換え (単色・RDO)・色違いごとの違いの塊
    public static partial class SpriteVariantBuilder
    {
        /// <summary>ほぼ不透明とみなす不透明度 (書き出しで 250 前後になっている画像もあるため 255 にしない)。</summary>
        const int SolidAlpha = 240;

        /// <summary>
        /// RDO: ASTC のブロック (16 バイト) を、ラスタ順で前にある似たブロック (左・上・左上・右上・最近の別のブロック) のバイト列に置き換える。
        /// ASTC のブロックは位置によらず同じ色に展開されるので、置き換え後の展開結果はコピー元の展開結果そのもの。
        /// 目標 (圧縮前のインデックス) との RMS の増え幅が maxIncrease 以内のときだけ置き換える。dec は置き換え後の展開結果に書き換える。
        /// </summary>
        /// <summary>
        /// ほぼ単色のブロックを単色 (ASTC の void-extent) にする: ブロックの画素を全部の色違いで描いた色が、ブロックの中のある画素の色から
        /// どれも maxDeltaE 以内なら、ブロックをその画素の値だけの単色ブロックにする。同じ値の単色ブロックはバイト列も同じなので LZ4 で縮む。
        /// dec (展開結果) も書き換える。端のはみ出すブロックはそのまま。palette = null ならインデックスが色そのもの。
        /// </summary>
        static byte[] UniformBlocks(byte[] raw, Color32[] dec, int w, int h, int bs, Color32[] palette, int G, int KR, bool snap, float maxDeltaE, out int replaced)
        {
            replaced = 0;
            int bx = (w + bs - 1) / bs, by = (h + bs - 1) / bs;
            if (raw.Length != bx * by * 16 || maxDeltaE <= 0) return raw;
            var outRaw = (byte[])raw.Clone();
            int K = palette == null ? 1 : KR, n = bs * bs;
            var pick = new int[bx * by];
            System.Threading.Tasks.Parallel.For(0, bx * by, b =>
            {
                pick[b] = -1;
                int x0 = b % bx * bs, y0 = b / bx * bs;
                if (x0 + bs > w || y0 + bs > h) return;
                // 乗算済みの色 (画素 × 色違い)
                var col = new float[n * K * 4];
                bool allSame = true;
                var first = dec[y0 * w + x0];
                for (int y = 0; y < bs; y++)
                    for (int x = 0; x < bs; x++)
                    {
                        var c = dec[(y0 + y) * w + x0 + x];
                        if (c.r != first.r || c.a != first.a || (palette == null && (c.g != first.g || c.b != first.b))) allSame = false;
                        int i = y * bs + x;
                        for (int k = 0; k < K; k++)
                        {
                            Quality.Recon(c, palette, G, k, out float r, out float g, out float bb, out float a, snap);
                            int o = (i * K + k) * 4;
                            col[o] = r; col[o + 1] = g; col[o + 2] = bb; col[o + 3] = a;
                        }
                    }

                bool IsVoid() => (outRaw[b * 16] == 0xFC) && (outRaw[b * 16 + 1] & 0x0F) == 0x0D;
                if (allSame && IsVoid()) return;
                float Max(int ci, float limit)
                {
                    float m = 0;
                    for (int i = 0; i < n && m <= limit; i++)
                        for (int k = 0; k < K; k++)
                        {
                            int o = (i * K + k) * 4, q = (ci * K + k) * 4;
                            m = Math.Max(m, DiceLayout.PremulDE(col[o], col[o + 1], col[o + 2], col[o + 3], col[q], col[q + 1], col[q + 2], col[q + 3]));
                        }

                    return m;
                }

                // 大まかに: 左上の画素から 2 倍を超えて離れた画素があれば単色にできない
                if (Max(0, maxDeltaE * 2) > maxDeltaE * 2) return;
                float best = float.MaxValue;
                int bi = -1;
                var seen = new HashSet<int>();
                for (int i = 0; i < n; i++)
                {
                    var c = dec[(y0 + i / bs) * w + x0 + i % bs];
                    int key = palette == null ? (c.r | c.g << 8 | c.b << 16 | c.a << 24) : (c.r | c.a << 8);
                    if (!seen.Add(key)) continue;
                    float m = Max(i, Math.Min(best, maxDeltaE));
                    if (m <= maxDeltaE && m < best) { best = m; bi = i; }
                }

                pick[b] = bi;
            });
            for (int b = 0; b < bx * by; b++)
            {
                if (pick[b] < 0) continue;
                int x0 = b % bx * bs, y0 = b / bx * bs;
                var c = dec[(y0 + pick[b] / bs) * w + x0 + pick[b] % bs];
                if (palette != null) c = new Color32(c.r, c.r, c.r, c.a);
                // 2D・LDR の void-extent: 先頭 12 ビット 0xDFC、範囲の座標はすべて 1 (範囲なし)、RGBA を UNORM16 で
                int o = b * 16;
                outRaw[o] = 0xFC;
                outRaw[o + 1] = 0xFD;
                for (int i = 2; i < 8; i++) outRaw[o + i] = 0xFF;
                byte[] ch = { c.r, c.g, c.b, c.a };
                for (int i = 0; i < 4; i++)
                {
                    outRaw[o + 8 + i * 2] = ch[i];
                    outRaw[o + 9 + i * 2] = ch[i];
                }

                for (int y = 0; y < bs; y++)
                    for (int x = 0; x < bs; x++) dec[(y0 + y) * w + x0 + x] = c;
                replaced++;
            }

            return outRaw;
        }

        /// <summary>色違いなしの画像を圧縮するとき、入力を変えて試す回数 (0 = 試さない)。</summary>
        internal static int PlainRounds = 1;
        /// <summary>大きな色の差 (細い線が消えるなど) を重く数える: 色の差 ΔE がこの値のとき 2 倍。</summary>
        internal static float PlainPeak = 6f;

        /// <summary>
        /// 色違いなしの画像の圧縮: Unity の ASTC の圧縮は色の 2 乗誤差だけを小さくするので、大きなブロックでは 1 画素の輪郭線のような
        /// 「画素数は少ないが目立つ色」が、まわりの色に置き換わって消える。入力を少し変えて (足りない分を足す・線を強める・ならす) 何度か圧縮し、
        /// ブロックごとに、目立ち方に合わせた誤差 (Lab の色の差。大きな差・まとまった差を重く) が一番小さいものを選ぶ。
        /// 戻り値 = 展開した画素と、選んだブロックを並べた生データ。
        /// </summary>
        static (Color32[] dec, byte[] raw) SearchPlain(Color32[] target, Color32[] dec0, float[] imp, float[] line, int w, int h, SVCFormat fmt, int quality, int rounds, System.Text.StringBuilder log)
        {
            int bs = SVCFormats.Block(fmt), bx = (w + bs - 1) / bs, by = (h + bs - 1) / bs, n = w * h;
            if (SVCFormats.CompressIndex(target, w, h, fmt, quality, out _, out byte[] raw) == null || raw == null || raw.Length != bx * by * 16 || rounds <= 0) return (dec0, raw != null && raw.Length == bx * by * 16 ? raw : null);
            raw = (byte[])raw.Clone();
            var dec = (Color32[])dec0.Clone();
            var tp = DiceLayout.Premultiplied(new[] { target }, w, h)[0];
            var tl = DiceLayout.LabPremulImage(tp);
            double[] Errors(Color32[] d)
            {
                var dl = DiceLayout.LabPremulImage(DiceLayout.Premultiplied(new[] { d }, w, h)[0]);
                var e = new double[bx * by];
                System.Threading.Tasks.Parallel.For(0, by, j =>
                {
                    var df = new float[bs * bs * 4];
                    for (int i = 0; i < bx; i++)
                    {
                        int x0 = i * bs, y0 = j * bs, bw = Math.Min(bs, w - x0), bh = Math.Min(bs, h - y0);
                        double s = 0;
                        for (int y = 0; y < bh; y++)
                            for (int x = 0; x < bw; x++)
                            {
                                int q = ((y0 + y) * w + x0 + x) * 4, o = (y * bs + x) * 4;
                                float v = 0;
                                for (int c = 0; c < 4; c++)
                                {
                                    df[o + c] = c == 3 ? (dl[q + 3] - tl[q + 3]) * 100 : dl[q + c] * dl[q + 3] - tl[q + c] * tl[q + 3];
                                    v += df[o + c] * df[o + c];
                                }

                                s += v * (1 + Math.Sqrt(v) / PlainPeak) * (imp != null ? imp[q >> 2] : 1);
                            }

                        // 2 × 2 のまとまりの平均の差 (まとまった色のずれは、細かいノイズより目立つ)
                        for (int y = 0; y + 1 < bh; y++)
                            for (int x = 0; x + 1 < bw; x++)
                            {
                                int o = (y * bs + x) * 4;
                                for (int c = 0; c < 4; c++)
                                {
                                    float m = 0.25f * (df[o + c] + df[o + 4 + c] + df[o + bs * 4 + c] + df[o + bs * 4 + 4 + c]);
                                    s += 2 * m * m;
                                }
                            }

                        // 4 × 4 のまとまりの平均の差 (線を残す代わりに、まわりの面の色がずれないように)
                        for (int y = 0; y + 3 < bh; y += 4)
                            for (int x = 0; x + 3 < bw; x += 4)
                                for (int c = 0; c < 4; c++)
                                {
                                    float a = 0;
                                    for (int yy = 0; yy < 4; yy++)
                                        for (int xx = 0; xx < 4; xx++) a += df[((y + yy) * bs + x + xx) * 4 + c];
                                    s += PlainFlat * a * a / 16;
                                }

                        e[j * bx + i] = s;
                    }
                });
                return e;
            }

            var best = Errors(dec);
            double e0 = best.Sum();
            var input = new float[n * 4];
            var tgt = new float[n * 4];
            for (int i = 0; i < n; i++)
            {
                tgt[i * 4] = target[i].r; tgt[i * 4 + 1] = target[i].g; tgt[i * 4 + 2] = target[i].b; tgt[i * 4 + 3] = target[i].a;
            }

            Array.Copy(tgt, input, input.Length);
            // まわり 3 × 3 の平均との差 (線を強める・ならす。透明な画素は混ぜない)
            var fine = new float[n * 4];
            System.Threading.Tasks.Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (target[i].a == 0) continue;
                    for (int c = 0; c < 3; c++)
                    {
                        float s = 0;
                        int m = 0;
                        for (int yy = Math.Max(0, y - 1); yy <= Math.Min(h - 1, y + 1); yy++)
                            for (int xx = Math.Max(0, x - 1); xx <= Math.Min(w - 1, x + 1); xx++)
                                if (target[yy * w + xx].a == target[i].a)
                                {
                                    s += tgt[(yy * w + xx) * 4 + c];
                                    m++;
                                }

                        fine[i * 4 + c] = tgt[i * 4 + c] - s / m;
                    }
                }
            });
            var wins = new List<int>();
            void Try(Func<int, float> f)
            {
                var v = new float[n * 4];
                var px = new Color32[n];
                System.Threading.Tasks.Parallel.For(0, n, i =>
                {
                    if (target[i].a == 0) return;
                    for (int c = 0; c < 3; c++) v[i * 4 + c] = Mathf.Clamp(f(i * 4 + c), 0, 255);
                    v[i * 4 + 3] = tgt[i * 4 + 3];
                    px[i] = new Color32((byte)Mathf.RoundToInt(v[i * 4]), (byte)Mathf.RoundToInt(v[i * 4 + 1]), (byte)Mathf.RoundToInt(v[i * 4 + 2]), target[i].a);
                });
                var d = SVCFormats.CompressIndex(px, w, h, fmt, quality, out _, out byte[] r);
                if (d != null && r != null && r.Length == raw.Length) Accept(d, r, v);
            }

            void Accept(Color32[] d, byte[] r, float[] v)
            {
                var e = Errors(d);
                int won = 0;
                for (int b = 0; b < e.Length; b++)
                {
                    if (e[b] >= best[b] * 0.98) continue;
                    best[b] = e[b];
                    won++;
                    Buffer.BlockCopy(r, b * 16, raw, b * 16, 16);
                    int x0 = b % bx * bs, y0 = b / bx * bs, bw = Math.Min(bs, w - x0), bh = Math.Min(bs, h - y0);
                    for (int y = 0; y < bh; y++)
                    {
                        int q = (y0 + y) * w + x0;
                        Array.Copy(d, q, dec, q, bw);
                        Array.Copy(v, q * 4, input, q * 4, bw * 4);
                    }
                }

                wins.Add(won);
            }

            foreach (float k in new[] { 0.5f, -0.4f }) Try(i => tgt[i] + k * fine[i]);
            if (line != null) Try(i => tgt[i] + line[i]);
            // ブロックの色を 2〜4 色にまとめたもの (面と線を分ける組が見つかりやすくなり、細い線が残る)
            foreach (int kc in PlainClusters)
            {
                var cl = ClusterBlocks(tgt, target, w, h, bs, kc);
                Try(i => cl[i]);
            }

            for (int round = 0; round < rounds; round++)
            {
                var cur = (float[])input.Clone();
                var cd = (Color32[])dec.Clone();
                float Res(int i) => tgt[i] - ((i & 3) == 0 ? cd[i >> 2].r : (i & 3) == 1 ? cd[i >> 2].g : cd[i >> 2].b);
                Try(i => cur[i] + 0.5f * Res(i));
                Try(i => cur[i] + Res(i));
            }

            if (PlainOwn)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var need = new bool[bx * by];
                int cnt = 0;
                double cut = PlainOwnError * bs * bs;
                for (int b = 0; b < need.Length; b++) if (need[b] = best[b] > cut) cnt++;
                var d = (Color32[])dec.Clone();
                var r = AstcIndexEncoder.EncodeColor(raw, d, target, imp, need, w, h, bs);
                Accept(d, r, tgt);
                log?.AppendLine($"  own encoder: {cnt} blocks tried, {wins[wins.Count - 1]} won, {sw.Elapsed.TotalSeconds:F2}s");
            }

            log?.AppendLine($"  plain block search: error {e0:F0} -> {best.Sum():F0}, wins [{string.Join(",", wins)}] of {bx * by}");
            return (dec, raw);
        }

        /// <summary>
        /// 区間とその圧縮のブロックの余り (どこからも描かれない画素) を、一番近い描く画素の色で埋める。透明な黒のままだと、
        /// 1 つの圧縮のブロックに絵と黒が同居して、区間の端の画質が落ちる。ブロック全部が余りの所はそのまま。埋めた画素の印を返す (無ければ null)。
        /// </summary>
        static bool[] FillSpare(Color32[] px, int w, int h, int bs, Func<int, int, bool> used)
        {
            if (bs <= 1) return null;
            var spare = new bool[px.Length];
            int count = 0;
            System.Threading.Tasks.Parallel.For(0, (h + bs - 1) / bs, b =>
            {
                var own = new List<(int x, int y)>();
                var rest = new List<(int x, int y)>();
                for (int x0 = 0; x0 < w; x0 += bs)
                {
                    own.Clear();
                    rest.Clear();
                    for (int y = b * bs; y < Math.Min(h, b * bs + bs); y++)
                        for (int x = x0; x < Math.Min(w, x0 + bs); x++)
                            (used(x, y) ? own : rest).Add((x, y));
                    if (own.Count == 0 || rest.Count == 0) continue;
                    foreach (var (x, y) in rest)
                    {
                        int best = int.MaxValue, from = 0;
                        foreach (var (ox, oy) in own)
                        {
                            int d = (ox - x) * (ox - x) + (oy - y) * (oy - y);
                            if (d < best) (best, from) = (d, oy * w + ox);
                        }

                        px[y * w + x] = px[from];
                        spare[y * w + x] = true;
                    }

                    System.Threading.Interlocked.Add(ref count, rest.Count);
                }
            });
            return count > 0 ? spare : null;
        }

        /// <summary>4 × 4 のまとまりの平均の差を、画素ごとの差に足す重み。</summary>
        internal static float PlainFlat = 12f;
        /// <summary>重みを付けて圧縮する自前のエンコーダも試すか、と、試すブロックの誤差 (1 画素あたり、ΔE の 2 乗) の下限。</summary>
        internal static bool PlainOwn = true;
        internal static double PlainOwnError = 1.5;

        /// <summary>目立つ細い線の重み: まわりが単純な所の線の画素の誤差を、最大で 1 + この倍に数える (0 = しない)。</summary>
        internal static float LineBoost = 4f;
        /// <summary>まわりとの差 (ΔE) がこれ以上の線は、目立つ細い線に数えない (20 手前から弱める)。</summary>
        internal static float LineStrong = 55f;
        /// <summary>目立つ細い線を、まわりとの差のこの割合だけ強めて記録する (縮小・圧縮で薄くなる分を先に補う)。</summary>
        internal static float LineEmphasis = 0.1f;

        /// <summary>
        /// 目立つ細い線 (1〜2 画素の輪郭線・文字) を探す。両どなりのどちらとも同じ向きに色が違う画素 = 線で、まわり 13 × 13 に線が少ない所ほど目立つ
        /// (織り目のように線だらけの所では、1 本ずつは目に付かない)。戻り値 = 画素の重み (1〜1 + LineBoost)。
        /// line = 線と、両どなりのうち色の近い方との差 (RGBA、0〜255) × 目立ち度。
        /// </summary>
        internal static float[] LineImportance(Color32[] img, int w, int h, out float[] line)
        {
            var res = LineImportance(DiceLayout.Premultiplied(new[] { img }, w, h)[0], w, h, out line, out _);
            for (int i = 0; i < line.Length; i++) line[i] *= 255f;
            return res;
        }

        /// <summary>LineImportance (乗算済み RGBA、0〜1)。line も 0〜1 の単位。sides = 線の画素ごとの、両どなりのうち色の近い方の画素の番号。</summary>
        internal static float[] LineImportance(float[] img, int w, int h, out float[] line, out int[] sides)
        {
            int n = w * h;
            var lab = DiceLayout.LabPremulImage(img);
            var ridge = new float[n];
            var ln = line = new float[n * 4];
            var sd = sides = new int[n];
            float Dist(int a, int b) { float s = 0; for (int c = 0; c < 3; c++) s += (lab[a * 4 + c] - lab[b * 4 + c]) * (lab[a * 4 + c] - lab[b * 4 + c]); return s; }
            System.Threading.Tasks.Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int q = y * w + x;
                    if (img[q * 4 + 3] < 0.98f) continue;
                    float best = 0;
                    int b1 = q;
                    for (int dir = 0; dir < 4; dir++)
                    {
                        int dx = dir == 1 ? 0 : 1, dy = dir == 0 ? 0 : dir == 3 ? -1 : 1;
                        for (int r1 = 1; r1 <= 2; r1++)
                        for (int r2 = 1; r2 <= 2; r2++)
                        {
                            int xa = x - dx * r1, ya = y - dy * r1, xb = x + dx * r2, yb = y + dy * r2;
                            if (xa < 0 || xb >= w || ya < 0 || yb < 0 || ya >= h || yb >= h) continue;
                            int a = ya * w + xa, b = yb * w + xb;
                            if (img[a * 4 + 3] < 0.98f || img[b * 4 + 3] < 0.98f) continue;
                            float d = 0;
                            for (int c = 0; c < 3; c++) d += (lab[q * 4 + c] - lab[a * 4 + c]) * (lab[q * 4 + c] - lab[b * 4 + c]);
                            // 色の違う面の境目の輪郭線 (茶色の面と白い壁の間など) は、明るさだけで見る
                            d = Math.Max(d, (lab[q * 4] - lab[a * 4]) * (lab[q * 4] - lab[b * 4]));
                            if (d > best) (best, b1) = (d, Dist(q, a) < Dist(q, b) ? a : b);
                        }
                    }

                    if (best <= 0) continue;
                    ridge[q] = Mathf.Sqrt(best);
                    sd[q] = b1;
                    for (int c = 0; c < 3; c++) ln[q * 4 + c] = img[q * 4 + c] - img[b1 * 4 + c];
                }
            });
            var act = (float[])ridge.Clone();
            EdgeSmooth.Smooth(ref act, w, h, 4f);
            var tt = new float[n];
            System.Threading.Tasks.Parallel.For(0, n, q =>
                // 黒い縁取りのようなはっきりした線は、縮小・圧縮しても消えないので数えない (かえって周りの色を崩す)
                tt[q] = ridge[q] <= 3 ? 0 : Mathf.Clamp01((ridge[q] - 3) / 6) * Mathf.Clamp01(2.4f - 5 * act[q] / ridge[q]) * Mathf.Clamp01((LineStrong - ridge[q]) / 20));
            // 線として続いている所だけ (ばらばらの点は数えない)。続いている線の途中の弱い画素は、まわりに合わせる
            var run = (float[])tt.Clone();
            EdgeSmooth.Smooth(ref run, w, h, 2f);
            var res = new float[n];
            System.Threading.Tasks.Parallel.For(0, n, q =>
            {
                float t = Mathf.Clamp01(run[q] * 8 - 0.4f) * Mathf.Clamp01((ridge[q] - 2) / 4);
                res[q] = 1 + LineBoost * t;
                for (int c = 0; c < 3; c++) ln[q * 4 + c] *= t;
            });
            return res;
        }

        internal static int[] PlainClusters = { 2, 3, 4 };

        /// <summary>ブロックごとに、画素の色を kc 色 (k-means。離れた色から始める) に置き換えた絵。</summary>
        static float[] ClusterBlocks(float[] tgt, Color32[] target, int w, int h, int bs, int kc)
        {
            var res = (float[])tgt.Clone();
            int bx = (w + bs - 1) / bs, by = (h + bs - 1) / bs;
            System.Threading.Tasks.Parallel.For(0, bx * by, b =>
            {
                int x0 = b % bx * bs, y0 = b / bx * bs;
                var px = new List<int>();
                for (int y = y0; y < Math.Min(h, y0 + bs); y++)
                    for (int x = x0; x < Math.Min(w, x0 + bs); x++)
                        if (target[y * w + x].a > 0) px.Add((y * w + x) * 4);
                if (px.Count <= kc) return;
                var ce = new float[kc * 3];
                var near = new float[px.Count];
                float D(int q, int c)
                {
                    float r = tgt[q] - ce[c * 3], g = tgt[q + 1] - ce[c * 3 + 1], bl = tgt[q + 2] - ce[c * 3 + 2];
                    return r * r + 2 * g * g + bl * bl;
                }

                for (int c = 0; c < 3; c++) ce[c] = px.Average(q => tgt[q + c]);
                // 平均から一番遠い画素、次に、今ある中心から一番遠い画素…を最初の中心にする
                for (int i = 0; i < near.Length; i++) near[i] = D(px[i], 0);
                for (int k = 0; k < kc; k++)
                {
                    int far = 0;
                    for (int i = 1; i < near.Length; i++) if (near[i] > near[far]) far = i;
                    for (int c = 0; c < 3; c++) ce[k * 3 + c] = tgt[px[far] + c];
                    for (int i = 0; i < near.Length; i++) near[i] = k == 0 ? D(px[i], 0) : Math.Min(near[i], D(px[i], k));
                }

                var own = new int[px.Count];
                for (int it = 0; it < 5; it++)
                {
                    var sum = new float[kc * 4];
                    for (int i = 0; i < own.Length; i++)
                    {
                        float bd = float.MaxValue;
                        for (int k = 0; k < kc; k++)
                        {
                            float d = D(px[i], k);
                            if (d < bd) { bd = d; own[i] = k; }
                        }

                        for (int c = 0; c < 3; c++) sum[own[i] * 4 + c] += tgt[px[i] + c];
                        sum[own[i] * 4 + 3]++;
                    }

                    for (int k = 0; k < kc; k++)
                        for (int c = 0; c < 3 && sum[k * 4 + 3] > 0; c++) ce[k * 3 + c] = sum[k * 4 + c] / sum[k * 4 + 3];
                }

                for (int i = 0; i < own.Length; i++)
                    for (int c = 0; c < 3; c++) res[px[i] + c] = ce[own[i] * 3 + c];
            });
            return res;
        }

        /// <summary>なめらかなブロックで、平均の色のずれ (RMS、0〜255) をこの倍だけ誤差に足す。画素ごとの差が小さくても、ブロックごとの色のずれは四角く見えるため。</summary>
        internal static float RdoFlatMean = 1f;
        /// <summary>なめらかとみなすブロック: 元の色のばらつき (RMS、0〜255) がこれ以下 (2 倍で 0 になるように弱める)。</summary>
        internal static float RdoFlatSpread = 4f;

        static byte[] RdoAstc(byte[] raw, Color32[] dec, Color32[] target, float[] imp, int w, int h, int bs, float maxIncrease, out int replaced)
        {
            replaced = 0;
            int bx = (w + bs - 1) / bs, by = (h + bs - 1) / bs;
            if (raw.Length != bx * by * 16) return raw;
            var outRaw = (byte[])raw.Clone();
            // 各ブロックの展開結果 (端のはみ出すブロックは持たない → コピー元・先に使わない)
            var blockPx = new Color32[bx * by][];
            for (int b = 0; b < bx * by; b++)
            {
                int x0 = b % bx * bs, y0 = b / bx * bs;
                if (x0 + bs > w || y0 + bs > h) continue;
                var p = new Color32[bs * bs];
                for (int y = 0; y < bs; y++)
                for (int x = 0; x < bs; x++) p[y * bs + x] = dec[(y0 + y) * w + x0 + x];
                blockPx[b] = p;
            }
            double Err(int b, Color32[] p, double limit = double.MaxValue)
            {
                int x0 = b % bx * bs, y0 = b / bx * bs;
                double e = 0, stop = limit < 1e6 ? limit * limit * (bs * bs * 4) * 1.0001 : double.MaxValue;
                for (int y = 0; y < bs && e <= stop; y++)
                for (int x = 0; x < bs; x++)
                {
                    var a = p[y * bs + x];
                    var t = target[(y0 + y) * w + x0 + x];
                    int dr = a.r - t.r, dg = a.g - t.g, db = a.b - t.b, da = a.a - t.a;
                    e += (dr * dr + dg * dg + db * db + da * da) * (imp != null ? imp[(y0 + y) * w + x0 + x] : 1);
                }
                return Math.Sqrt(e / (bs * bs * 4));
            }
            // ブロックの平均 (4 チャンネル): 誤差 (RMS) は平均の差より小さくならないので、候補を素早く外せる
            double[] Mean(Color32[] p)
            {
                double r = 0, g = 0, b2 = 0, a = 0;
                foreach (var c in p) { r += c.r; g += c.g; b2 += c.b; a += c.a; }
                return new[] { r / p.Length, g / p.Length, b2 / p.Length, a / p.Length };
            }
            var tMean = new double[bx * by][];
            var dMean = new double[bx * by][];
            var flat = new double[bx * by];
            // 平均の色のずれ (RMS): ブロック b の元の色と、ブロック c の展開結果
            double MeanGap(int b, int c)
            {
                double[] t = tMean[b], d = dMean[c];
                return Math.Sqrt(((t[0] - d[0]) * (t[0] - d[0]) + (t[1] - d[1]) * (t[1] - d[1]) + (t[2] - d[2]) * (t[2] - d[2]) + (t[3] - d[3]) * (t[3] - d[3])) / 4);
            }

            for (int b = 0; b < bx * by; b++)
            {
                if (blockPx[b] == null) continue;
                dMean[b] = Mean(blockPx[b]);
                int x0 = b % bx * bs, y0 = b / bx * bs;
                var tp = new Color32[bs * bs];
                for (int y = 0; y < bs; y++)
                for (int x = 0; x < bs; x++) tp[y * bs + x] = target[(y0 + y) * w + x0 + x];
                var mt = tMean[b] = Mean(tp);
                double v = 0;
                foreach (var c in tp) v += (c.r - mt[0]) * (c.r - mt[0]) + (c.g - mt[1]) * (c.g - mt[1]) + (c.b - mt[2]) * (c.b - mt[2]) + (c.a - mt[3]) * (c.a - mt[3]);
                flat[b] = RdoFlatMean * Math.Min(1, Math.Max(0, 2 - Math.Sqrt(v / (tp.Length * 4)) / RdoFlatSpread));
            }
            // 候補: LZ4 の窓 (64 KB = 4096 ブロック) の中の、前の別の内容のブロック (同じ内容は一番新しいものだけ)
            const int Window = 4000;
            var lastOf = new Dictionary<(ulong, ulong), int>();
            (ulong, ulong) Key(int b) => (BitConverter.ToUInt64(outRaw, b * 16), BitConverter.ToUInt64(outRaw, b * 16 + 8));
            var recent = new List<int>(); // 窓の中の別の内容のブロック (古い順。外れたもの・置き換わったものは使うときに外す)
            for (int b = 0; b < bx * by; b++)
            {
                if (blockPx[b] != null && !(lastOf.TryGetValue(Key(b), out int last) && last >= b - Window))
                {
                    double e0 = Err(b, blockPx[b]) + flat[b] * MeanGap(b, b);
                    int best = -1;
                    double bestE = e0 + maxIncrease;
                    for (int ri = recent.Count - 1; ri >= 0; ri--)
                    {
                        int c = recent[ri];
                        if (c < b - Window) break;
                        if (blockPx[c] == null || lastOf[Key(c)] != c) continue;
                        double gap = MeanGap(b, c);
                        if (gap * (1 + flat[b]) > bestE) continue;
                        double e = Err(b, blockPx[c], bestE - flat[b] * gap) + flat[b] * gap;
                        if (e <= bestE) { bestE = e; best = c; }
                    }
                    if (best >= 0)
                    {
                        Buffer.BlockCopy(outRaw, best * 16, outRaw, b * 16, 16);
                        blockPx[b] = blockPx[best];
                        dMean[b] = dMean[best];
                        int x0 = b % bx * bs, y0 = b / bx * bs;
                        for (int y = 0; y < bs; y++)
                        for (int x = 0; x < bs; x++) dec[(y0 + y) * w + x0 + x] = blockPx[b][y * bs + x];
                        replaced++;
                    }
                }
                lastOf[Key(b)] = b;
                recent.Add(b);
            }
            return outRaw;
        }

        /// <summary>
        /// 画像の最適加工 (strength 0〜1): 全部の色違いをまとめて (同じ所を同じように) 加工するので、パレットの番号の対応は崩れない。
        /// 1. 輪郭を残すぼかし (バイリニア・フィルター): となりの画素との色の差 (全色違い・乗算済み RGBA の最大) が小さいものだけを
        ///    混ぜる。ノイズ・ディザの細かい揺れが消え、輪郭は残る。強いほど回数と混ぜる色の差の幅が増える
        /// 2. ほぼ平らな所をそろえる: まわり 8 画素がすべて近い色なら、その平均にする (色の数が減り、圧縮・共有・縮小記録しやすい)
        /// 3. 線対称をそろえる (共有するとき): 対称線が見つかれば、対称な位置の画素の色の差 (全色違い・乗算済みの最大) が小さいものを
        ///    両方とも平均の色にする (ブロックの共有の判定に通りやすくなる。片方の色違いだけ違う所 (バッジなど) は差が大きいので変えない)
        /// 不透明度は変えない (輪郭の形を保つ)。
        /// </summary>
        /// <summary>
        /// 色違いごとの「明らかにものが違う塊」(バッジなど): 色違いごとの差分 (DifferenceDetector) の上下左右につながった塊のうち、
        /// 16 画素以上で、予測した色との差 (RMS) が同一箇所の許容誤差を超えるもの。塊が 1 画素でもかかるブロックは、その色違い専用にする。
        /// </summary>
        internal static bool[][] ConfirmedVariantBlobs(bool[][] vd, float[][] residual, int w, int h, float tolerance /* 目立ち度 ΔE */)
        {
            if (vd == null) return null;
            int n = w * h;
            var res = new bool[vd.Length][];
            var comp = new int[n];
            var members = new List<int>();
            var st = new Stack<int>();
            for (int k = 0; k < vd.Length; k++)
            {
                res[k] = new bool[n];
                var m = vd[k];
                if (m == null) continue;
                Array.Clear(comp, 0, n);
                for (int s0 = 0; s0 < n; s0++)
                {
                    if (!m[s0] || comp[s0] != 0) continue;
                    members.Clear();
                    comp[s0] = 1;
                    st.Push(s0);
                    float vmax = 0;
                    while (st.Count > 0)
                    {
                        int q = st.Pop(), x = q % w;
                        members.Add(q);
                        if (residual != null) vmax = Math.Max(vmax, residual[k][q]);
                        if (x > 0 && m[q - 1] && comp[q - 1] == 0) { comp[q - 1] = 1; st.Push(q - 1); }
                        if (x + 1 < w && m[q + 1] && comp[q + 1] == 0) { comp[q + 1] = 1; st.Push(q + 1); }
                        if (q >= w && m[q - w] && comp[q - w] == 0) { comp[q - w] = 1; st.Push(q - w); }
                        if (q + w < n && m[q + w] && comp[q + w] == 0) { comp[q + w] = 1; st.Push(q + w); }
                    }

                    if (members.Count < 16) continue;
                    if (residual != null && vmax <= tolerance) continue; // 目立つ画素 (目立ち度が許容誤差を超える) が 1 つも無い塊は違うとみなさない
                    foreach (int q in members) res[k][q] = true;
                }
            }

            return res;
        }

        /// <summary>
        /// 違う塊の全体: seedVal が seedThr 以上の画素を種に、grow が growThr 以上の画素を上下左右につながる限り広げ、最後に 1 画素広げる
        /// (ヒステリシスのしきい値。ぼかしで薄くなる塊の縁・細い先も塊に入れる)。
        /// </summary>
        internal static bool[] BlobExtent(float[] seedVal, float[] grow, int w, int h, float seedThr, float growThr)
        {
            int n = w * h;
            var blob = new bool[n];
            var st = new Stack<int>();
            for (int q = 0; q < n; q++)
                if (seedVal[q] >= seedThr && grow[q] >= growThr && !blob[q])
                {
                    blob[q] = true;
                    st.Push(q);
                }

            while (st.Count > 0)
            {
                int q = st.Pop(), x = q % w;
                if (x > 0 && !blob[q - 1] && grow[q - 1] >= growThr) { blob[q - 1] = true; st.Push(q - 1); }
                if (x + 1 < w && !blob[q + 1] && grow[q + 1] >= growThr) { blob[q + 1] = true; st.Push(q + 1); }
                if (q >= w && !blob[q - w] && grow[q - w] >= growThr) { blob[q - w] = true; st.Push(q - w); }
                if (q + w < n && !blob[q + w] && grow[q + w] >= growThr) { blob[q + w] = true; st.Push(q + w); }
            }

            // 種が無くても、ぼかした差が基準以上の所は白
            for (int q = 0; q < n; q++) blob[q] |= seedVal[q] >= seedThr;
            var res = (bool[])blob.Clone();
            for (int q = 0; q < n; q++)
            {
                if (!blob[q]) continue;
                int x = q % w;
                if (x > 0) res[q - 1] = true;
                if (x + 1 < w) res[q + 1] = true;
                if (q >= w) res[q - w] = true;
                if (q + w < n) res[q + w] = true;
            }

            return res;
        }

        /// <summary>
        /// 線対称で反対側と違う塊 (模様・バッジ・非対称な飾り): 反転して重ねた差の目立ち度 (全色違いの最大) が許容度 (ΔE) を超える画素を種に、
        /// 半分以上の画素へ塊の全体を広げる (BlobExtent)。A = 対称線 (画素 i の相手 = A − i)。
        /// </summary>
        static bool[] MirrorDiffBlobs(Color32[][] work, int w, int h, int A, bool vertical, float thr)
        {
            int n = w * h;
            var mx = new float[n];
            foreach (var px in work)
            {
                var pmf = new float[n * 4];
                for (int q = 0; q < n; q++)
                {
                    float a = px[q].a / 255f;
                    pmf[q * 4] = px[q].r / 255f * a;
                    pmf[q * 4 + 1] = px[q].g / 255f * a;
                    pmf[q * 4 + 2] = px[q].b / 255f * a;
                    pmf[q * 4 + 3] = a;
                }

                var lab = DiceLayout.LabPremulImage(pmf);
                var con = DiceLayout.ContrastMap(lab, w, h);
                System.Threading.Tasks.Parallel.For(0, h, y =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        int sx = vertical ? x : A - x, sy = vertical ? A - y : y;
                        int q = y * w + x;
                        float v = DiceLayout.Visibility(lab, q, lab, w, h, sx, sy, con[q]);
                        if (v > mx[q]) mx[q] = v;
                    }
                });
            }

            return BlobExtent(mx, mx, w, h, thr, thr * 0.5f);
        }

        /// <summary>
        /// 「線対称は共有を前提とする」: 反対側と違う塊 (MirrorDiffBlobs) とそのまわり以外は、後の側を最初の側の反転そのものにする
        /// (全部の色違い・不透明度も)。塊から blend 画素かけて、元の絵から反転した絵へなめらかに移る。戻り値 = 変えた画素の数。
        /// </summary>
        static int FlipExceptDiff(Color32[][] work, int w, int h, int A, bool vertical, float thr, int blend)
        {
            int n = w * h;
            var blob = MirrorDiffBlobs(work, w, h, A, vertical, thr);
            // 塊からの距離 (上下左右。blend まで)
            var dist = new int[n];
            var queue = new Queue<int>();
            for (int q = 0; q < n; q++)
            {
                dist[q] = blob[q] ? 0 : int.MaxValue;
                if (blob[q]) queue.Enqueue(q);
            }

            while (queue.Count > 0)
            {
                int q = queue.Dequeue();
                if (dist[q] >= blend) continue;
                int x = q % w;
                foreach (int u in new[] { x > 0 ? q - 1 : -1, x + 1 < w ? q + 1 : -1, q - w, q + w })
                {
                    if (u < 0 || u >= n || dist[u] != int.MaxValue) continue;
                    dist[u] = dist[q] + 1;
                    queue.Enqueue(u);
                }
            }

            int changed = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int sx = vertical ? x : A - x, sy = vertical ? A - y : y;
                    // 後の側だけ (対称線の上の画素は変えない)
                    if (vertical ? sy >= y : sx >= x) continue;
                    if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                    int q = y * w + x, qs = sy * w + sx;
                    int dd = Math.Min(dist[q], dist[qs]);
                    // 塊から離れた所は反転した絵 (t = 1)、塊の中は元の絵 (t = 0)。間は blend 画素かけて移る (0 なら塊の境で切り替える)
                    float t = dd == int.MaxValue ? 1f : blend <= 0 ? (dd == 0 ? 0f : 1f) : Mathf.Clamp01(dd / (float)(blend + 1));
                    if (t <= 0) continue;
                    bool any = false;
                    foreach (var px in work)
                    {
                        var c = px[q];
                        var m = px[qs];
                        float a1 = c.a / 255f, a2 = m.a / 255f;
                        float a = a1 + (a2 - a1) * t;
                        float r = c.r * a1 + (m.r * a2 - c.r * a1) * t, g = c.g * a1 + (m.g * a2 - c.g * a1) * t, b = c.b * a1 + (m.b * a2 - c.b * a1) * t;
                        var v = a > 0
                            ? new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(r / a), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(g / a), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt(b / a), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255), 0, 255))
                            : new Color32(0, 0, 0, 0);
                        if (v.r != c.r || v.g != c.g || v.b != c.b || v.a != c.a) any = true;
                        px[q] = v;
                    }

                    if (any) changed++;
                }

            return changed;
        }

        /// <summary>
        /// 浮いた画素を消す (画像の最適加工): パレットの位置 (インデックス) がまわりと大きく離れて、圧縮の誤差・色のにじみの元になる
        /// - 3 色の混合点: 3 つの面が接する所で、3 色を混ぜた色になった画素 (となりのどの 2 色の間にも乗らない)
        /// - 1 ドットの珍しい色: まわりのどれとも違い、画像全体でもほとんど無い色の画素
        /// を、まわりの (浮いていない) 画素のうち一番近い色で塗る。となりのどれかに近い画素・2 色の境目のなじみ (2 色の間に乗る色) は残す。
        /// 下限 (ΔE) は加工度 100 で 13、1 で 100 (StrayDeltaE。加工度が高いほど多く消す)。全部の色違いで浮いている画素は、全部の色違いで同じ位置の色で
        /// 塗る (インデックスの対応を崩さない)。一部の色違いだけで浮いている画素は、その色違いだけ絵が違う所 (似ているとなりの並びが
        /// 色違いで違う。バッジなど) なら、その色違いだけ塗る。
        /// まわり 3 × 3 が全部不透明な画素だけ。戻り値 = 塗った画素の数。
        /// </summary>
        /// <summary>最適加工度 (0〜1) → 浮いた画素とみなす色の差の下限 (ΔE)。100 % で 13、1 % で 100 (間は比例)。</summary>
        internal static float StrayDeltaE(float strength) => Mathf.Clamp(100f - 87f * (strength - 0.01f) / 0.99f, 13f, 100f);

        internal static int RemoveStrayPixels(Color32[][] src, int w, int h, float strength, out int mix3, out int rare)
        {
            mix3 = rare = 0;
            if (strength <= 0 || w < 3 || h < 3) return 0;
            float T = StrayDeltaE(strength), T2 = T * T, seg = T * 0.5f, seg2 = seg * seg;
            int K = src.Length, n = w * h;
            var lab = new float[K][];
            var opaque = new bool[n];
            for (int i = 0; i < n; i++)
            {
                bool o = true;
                for (int k = 0; k < K && o; k++) o = src[k][i].a >= SolidAlpha;
                opaque[i] = o;
            }

            // 色の数 (L*a*b* を 5 刻みの升に。色違いごと)
            var hist = new Dictionary<int, int>[K];
            int opaqueN = opaque.Count(o => o);
            int rareN = Math.Max(3, (int)(opaqueN * 0.0003f));
            static int Bin(float v) => Mathf.FloorToInt(v / 5f);
            static int Key(int l, int a, int b) => ((l + 64) << 16) | ((a + 128) << 8) | (b + 128);
            for (int k = 0; k < K; k++)
            {
                lab[k] = new float[n * 3];
                var px = src[k];
                var lk = lab[k];
                System.Threading.Tasks.Parallel.For(0, n, i =>
                {
                    var c = px[i];
                    DiceLayout.ToLab(c.r / 255f, c.g / 255f, c.b / 255f, out lk[i * 3], out lk[i * 3 + 1], out lk[i * 3 + 2]);
                });
                var hk = hist[k] = new Dictionary<int, int>();
                for (int i = 0; i < n; i++)
                {
                    if (!opaque[i]) continue;
                    int key = Key(Bin(lk[i * 3]), Bin(lk[i * 3 + 1]), Bin(lk[i * 3 + 2]));
                    hk.TryGetValue(key, out int cnt);
                    hk[key] = cnt + 1;
                }
            }

            int Count(int k, int i)
            {
                var lk = lab[k];
                int l = Bin(lk[i * 3]), a = Bin(lk[i * 3 + 1]), b = Bin(lk[i * 3 + 2]), sum = 0;
                for (int dl = -1; dl <= 1; dl++)
                    for (int da = -1; da <= 1; da++)
                        for (int db = -1; db <= 1; db++)
                            if (hist[k].TryGetValue(Key(l + dl, a + da, b + db), out int cnt))
                                sum += cnt;
                return sum;
            }

            float D2(float[] l, int i, int j)
            {
                float a = l[i * 3] - l[j * 3], b = l[i * 3 + 1] - l[j * 3 + 1], c = l[i * 3 + 2] - l[j * 3 + 2];
                return a * a + b * b + c * c;
            }

            // 点 p から線分 ab への距離の 2 乗
            float Seg2(float[] l, int p, int a, int b)
            {
                float ux = l[b * 3] - l[a * 3], uy = l[b * 3 + 1] - l[a * 3 + 1], uz = l[b * 3 + 2] - l[a * 3 + 2];
                float vx = l[p * 3] - l[a * 3], vy = l[p * 3 + 1] - l[a * 3 + 1], vz = l[p * 3 + 2] - l[a * 3 + 2];
                float uu = ux * ux + uy * uy + uz * uz;
                float t = uu > 1e-6f ? Mathf.Clamp01((ux * vx + uy * vy + uz * vz) / uu) : 0;
                float dx = vx - ux * t, dy = vy - uy * t, dz = vz - uz * t;
                return dx * dx + dy * dy + dz * dz;
            }

            // 点 p が三角形 abc の中 (平面からの距離が seg 以下で、重心座標がどれも −0.05 以上) か
            bool InTri(float[] l, int p, int a, int b, int c)
            {
                float ux = l[b * 3] - l[a * 3], uy = l[b * 3 + 1] - l[a * 3 + 1], uz = l[b * 3 + 2] - l[a * 3 + 2];
                float vx = l[c * 3] - l[a * 3], vy = l[c * 3 + 1] - l[a * 3 + 1], vz = l[c * 3 + 2] - l[a * 3 + 2];
                float wx = l[p * 3] - l[a * 3], wy = l[p * 3 + 1] - l[a * 3 + 1], wz = l[p * 3 + 2] - l[a * 3 + 2];
                float uu = ux * ux + uy * uy + uz * uz, vv = vx * vx + vy * vy + vz * vz, uv = ux * vx + uy * vy + uz * vz;
                float wu = wx * ux + wy * uy + wz * uz, wv = wx * vx + wy * vy + wz * vz, det = uu * vv - uv * uv;
                if (det < 1e-3f) return false;
                float s1 = (wu * vv - wv * uv) / det, s2 = (wv * uu - wu * uv) / det;
                if (s1 < -0.05f || s2 < -0.05f || s1 + s2 > 1.05f) return false;
                float rx = wx - ux * s1 - vx * s2, ry = wy - uy * s1 - vy * s2, rz = wz - uz * s1 - vz * s2;
                return rx * rx + ry * ry + rz * rz <= seg2;
            }

            int[] Nb(int x, int y) => new[] { (y - 1) * w + x - 1, (y - 1) * w + x, (y - 1) * w + x + 1, y * w + x - 1, y * w + x + 1, (y + 1) * w + x - 1, (y + 1) * w + x, (y + 1) * w + x + 1 };

            // 0 = 浮いていない (となりに近い・2 色の間)、1 = 3 色の混合点、2 = 珍しい色、3 = 浮いているが消さない (よくある色の点)
            var kind = new byte[K][];
            for (int k = 0; k < K; k++) kind[k] = new byte[n];
            System.Threading.Tasks.Parallel.For(1, h - 1, y =>
            {
                for (int x = 1; x < w - 1; x++)
                {
                    int i = y * w + x;
                    if (!opaque[i]) continue;
                    var nb = Nb(x, y);
                    bool allOp = true;
                    foreach (int j in nb) allOp &= opaque[j];
                    if (!allOp) continue;
                    for (int k = 0; k < K; k++)
                    {
                        var l = lab[k];
                        bool near = false;
                        foreach (int j in nb)
                            if (D2(l, i, j) <= T2)
                            {
                                near = true;
                                break;
                            }

                        if (near) continue;
                        bool onSeg = false;
                        for (int a = 0; a < 8 && !onSeg; a++)
                            for (int b = a + 1; b < 8 && !onSeg; b++)
                                onSeg = Seg2(l, i, nb[a], nb[b]) <= seg2;
                        if (onSeg) continue;
                        bool tri = false;
                        for (int a = 0; a < 8 && !tri; a++)
                            for (int b = a + 1; b < 8 && !tri; b++)
                                for (int c = b + 1; c < 8 && !tri; c++)
                                    tri = InTri(l, i, nb[a], nb[b], nb[c]);
                        kind[k][i] = (byte)(tri ? 1 : Count(k, i) < rareN ? 2 : 3);
                    }
                }
            });

            // 似ているとなりの並び (ΔE が下限以下のとなりのビット)。色違いで並びが違う所は、色違いごとに絵が違う所 (バッジなど)
            int SimMask(int k, int x, int y)
            {
                int m = 0, b = 0, i0 = y * w + x;
                foreach (int j in Nb(x, y))
                {
                    if (D2(lab[k], i0, j) <= T2) m |= 1 << b;
                    b++;
                }

                return m;
            }

            // 塗る位置 (色違いごと。−1 = 塗らない)
            var fill = new int[K][];
            for (int k = 0; k < K; k++)
            {
                fill[k] = new int[n];
                for (int i = 0; i < n; i++) fill[k][i] = -1;
            }

            int m3 = 0, rr = 0;
            System.Threading.Tasks.Parallel.For(1, h - 1, y =>
            {
                for (int x = 1; x < w - 1; x++)
                {
                    int i = y * w + x;
                    int cnt = 0;
                    bool isMix = false;
                    for (int k = 0; k < K; k++)
                    {
                        if (kind[k][i] == 1 || kind[k][i] == 2) cnt++;
                        isMix |= kind[k][i] == 1;
                    }

                    if (cnt == 0) continue;
                    int best = -1;
                    if (cnt == K)
                    {
                        // 全部の色違いで浮いている: 全部の色違いで同じ位置の色で塗る (インデックスの対応を崩さない)。浮いていないとなりのうち ΔE の和が最小
                        float bestSum = float.MaxValue;
                        foreach (int j in Nb(x, y))
                        {
                            bool stray = false;
                            for (int k = 0; k < K; k++) stray |= kind[k][j] != 0;
                            if (stray) continue;
                            float sum = 0;
                            for (int k = 0; k < K; k++) sum += (float)Math.Sqrt(D2(lab[k], i, j));
                            if (sum < bestSum)
                            {
                                bestSum = sum;
                                best = j;
                            }
                        }

                        if (best < 0) continue;
                        for (int k = 0; k < K; k++) fill[k][i] = best;
                    }
                    else
                    {
                        // 一部の色違いだけで浮いている: その色違いだけ絵が違う所 (似ているとなりの並びが色違いで違う) なら、その色違いだけ塗る
                        // (並びが同じ所で 1 つの色違いだけ塗ると、色違いの間で絵がずれるので塗らない)
                        bool differs = false;
                        int m0 = SimMask(0, x, y);
                        for (int k = 1; k < K && !differs; k++) differs = SimMask(k, x, y) != m0;
                        if (!differs) continue;
                        for (int k = 0; k < K; k++)
                        {
                            if (kind[k][i] != 1 && kind[k][i] != 2) continue;
                            float bd = float.MaxValue;
                            int bj = -1;
                            foreach (int j in Nb(x, y))
                            {
                                if (kind[k][j] != 0) continue;
                                float d2 = D2(lab[k], i, j);
                                if (d2 < bd)
                                {
                                    bd = d2;
                                    bj = j;
                                }
                            }

                            if (bj < 0) continue;
                            fill[k][i] = bj;
                            best = bj;
                        }

                        if (best < 0) continue;
                    }

                    if (isMix) System.Threading.Interlocked.Increment(ref m3);
                    else System.Threading.Interlocked.Increment(ref rr);
                }
            });

            int changed = 0;
            var orig = src.Select(a => (Color32[])a.Clone()).ToArray();
            for (int i = 0; i < n; i++)
            {
                bool any = false;
                for (int k = 0; k < K; k++)
                {
                    if (fill[k][i] < 0) continue;
                    src[k][i] = orig[k][fill[k][i]];
                    any = true;
                }

                if (any) changed++;
            }

            mix3 = m3;
            rare = rr;
            return changed;
        }

        /// <summary>
        /// わずかなノイズを均す (画像の最適加工): 描くときに 4 画素のインデックスが同じになり、パレットを 1 回だけ読む所を増やすため、
        /// 見分けにくい色の揺れ (加工度 100 で ΔE 2 未満、25 で 0.5 未満。加工度に比例) を消す。
        /// 判定は「3 × 3 の平面のあてはめ」: まわり 3 × 3 の色 (L*a*b*) に傾いた平面を最小二乗であてはめ、
        /// - 中心の画素の平面からのずれが下限未満 (=見分けにくい揺れ。意図した点はずれが大きいので残る)
        /// - 3 × 3 のどの画素も平面からのずれが下限の 2 倍以下 (輪郭・線・模様の近くではない)
        /// を全部の色違いで満たす画素を、平面の中心の値 (= 3 × 3 の平均。なめらかなグラデーションは平面に乗るので変わらない) にする。
        /// 2 回くり返す。不透明でない画素・不透明度は変えない。戻り値 = 変えた画素の数 (のべ)。
        /// </summary>
        internal static int SmoothFlatNoise(Color32[][] src, int w, int h, float strength)
        {
            float thr = 2f * strength;
            if (thr <= 0) return 0;
            int K = src.Length, n = w * h, changed = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                // L*a*b* (色違いごと)
                var lab = new float[K][];
                for (int k = 0; k < K; k++)
                {
                    lab[k] = new float[n * 3];
                    var px = src[k];
                    var lk = lab[k];
                    System.Threading.Tasks.Parallel.For(0, n, i =>
                    {
                        var c = px[i];
                        DiceLayout.ToLab(c.r / 255f, c.g / 255f, c.b / 255f, out lk[i * 3], out lk[i * 3 + 1], out lk[i * 3 + 2]);
                    });
                }

                var ok = new bool[n];
                float thr2 = thr * thr, edge2 = 4 * thr2;
                System.Threading.Tasks.Parallel.For(1, h - 1, y =>
                {
                    for (int x = 1; x < w - 1; x++)
                    {
                        int q = y * w + x;
                        bool good = true;
                        for (int k = 0; k < K && good; k++)
                        {
                            var px = src[k];
                            for (int dy = -1; dy <= 1 && good; dy++)
                                for (int dx = -1; dx <= 1 && good; dx++)
                                    if (px[q + dy * w + dx].a < 250) good = false;
                            if (!good) break;
                            var l = lab[k];
                            // 平面 a + b·dx + c·dy の最小二乗 (3 × 3 で Σdx² = 6。中心の値 a = 3 × 3 の平均)
                            float[] mean = new float[3], gx = new float[3], gy = new float[3];
                            for (int dy = -1; dy <= 1; dy++)
                                for (int dx = -1; dx <= 1; dx++)
                                {
                                    int o = (q + dy * w + dx) * 3;
                                    for (int c = 0; c < 3; c++)
                                    {
                                        mean[c] += l[o + c] / 9f;
                                        gx[c] += l[o + c] * dx / 6f;
                                        gy[c] += l[o + c] * dy / 6f;
                                    }
                                }

                            for (int dy = -1; dy <= 1 && good; dy++)
                                for (int dx = -1; dx <= 1 && good; dx++)
                                {
                                    int o = (q + dy * w + dx) * 3;
                                    float e = 0;
                                    for (int c = 0; c < 3; c++)
                                    {
                                        float r = l[o + c] - (mean[c] + gx[c] * dx + gy[c] * dy);
                                        e += r * r;
                                    }

                                    if (dx == 0 && dy == 0 ? e >= thr2 : e > edge2) good = false;
                                }
                        }

                        ok[q] = good;
                    }
                });

                var next = new Color32[K][];
                int cnt = 0;
                for (int k = 0; k < K; k++)
                {
                    var px = src[k];
                    var nx = (Color32[])px.Clone();
                    for (int q = 0; q < n; q++)
                    {
                        if (!ok[q]) continue;
                        int x = q % w, y = q / w;
                        float r = 0, g = 0, b = 0;
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                var c = px[(y + dy) * w + x + dx];
                                r += c.r;
                                g += c.g;
                                b += c.b;
                            }

                        var o = px[q];
                        var v = new Color32((byte)Mathf.RoundToInt(r / 9f), (byte)Mathf.RoundToInt(g / 9f), (byte)Mathf.RoundToInt(b / 9f), o.a);
                        if (k == 0 && (v.r != o.r || v.g != o.g || v.b != o.b)) cnt++;
                        nx[q] = v;
                    }

                    next[k] = nx;
                }

                for (int k = 0; k < K; k++) Array.Copy(next[k], src[k], n);
                changed += cnt;
            }

            changed += FlattenFlatAreas(src, w, h, thr);
            return changed;
        }

        /// <summary>
        /// 平らな所をぴったり同じ色にする (SmoothFlatNoise の続き): 平均しただけでは色がわずかに揺れたまま残り、インデックスも揺れる。
        /// 3 × 3 の平面の傾きがほぼ無い (下限の 1/4 未満) 画素を「平らな画素」とし、平らな画素どうしを、種の画素の色から ΔE が下限未満の
        /// 範囲だけつなげて (グラデーションは傾きがあるので平らな画素にならず、つながらない)、つながった所を平均の色にそろえる (全部の色違いで)。
        /// 戻り値 = 変えた画素の数。
        /// </summary>
        static int FlattenFlatAreas(Color32[][] src, int w, int h, float thr)
        {
            int K = src.Length, n = w * h;
            var lab = new float[K][];
            for (int k = 0; k < K; k++)
            {
                lab[k] = new float[n * 3];
                var px = src[k];
                var lk = lab[k];
                System.Threading.Tasks.Parallel.For(0, n, i =>
                {
                    var c = px[i];
                    DiceLayout.ToLab(c.r / 255f, c.g / 255f, c.b / 255f, out lk[i * 3], out lk[i * 3 + 1], out lk[i * 3 + 2]);
                });
            }

            var flat = new bool[n];
            float g2 = thr * 0.25f * (thr * 0.25f);
            System.Threading.Tasks.Parallel.For(1, h - 1, y =>
            {
                for (int x = 1; x < w - 1; x++)
                {
                    int q = y * w + x;
                    bool good = true;
                    for (int k = 0; k < K && good; k++)
                    {
                        var px = src[k];
                        var l = lab[k];
                        float gg = 0;
                        for (int c = 0; c < 3; c++)
                        {
                            float gx = 0, gy = 0;
                            for (int dy = -1; dy <= 1; dy++)
                                for (int dx = -1; dx <= 1; dx++)
                                {
                                    if (px[q + dy * w + dx].a < 250) good = false;
                                    float v = l[(q + dy * w + dx) * 3 + c];
                                    gx += v * dx / 6f;
                                    gy += v * dy / 6f;
                                }

                            gg += gx * gx + gy * gy;
                        }

                        if (gg >= g2) good = false;
                    }

                    flat[q] = good;
                }
            });

            float Dist2(int a, int b)
            {
                float m = 0;
                for (int k = 0; k < K; k++)
                {
                    var l = lab[k];
                    float d0 = l[a * 3] - l[b * 3], d1 = l[a * 3 + 1] - l[b * 3 + 1], d2 = l[a * 3 + 2] - l[b * 3 + 2];
                    m = Math.Max(m, d0 * d0 + d1 * d1 + d2 * d2);
                }

                return m;
            }

            var comp = new int[n];
            for (int i = 0; i < n; i++) comp[i] = -1;
            float t2 = thr * thr;
            int changed = 0;
            var stack = new Stack<int>();
            var members = new List<int>();
            for (int seed = 0; seed < n; seed++)
            {
                if (!flat[seed] || comp[seed] >= 0) continue;
                members.Clear();
                comp[seed] = seed;
                stack.Push(seed);
                while (stack.Count > 0)
                {
                    int q = stack.Pop();
                    members.Add(q);
                    int x = q % w, y = q / w;
                    foreach (int u in new[] { q - 1, q + 1, q - w, q + w })
                    {
                        if (u < 0 || u >= n || comp[u] >= 0 || !flat[u]) continue;
                        if ((u == q - 1 && x == 0) || (u == q + 1 && x == w - 1)) continue;
                        if (Dist2(seed, u) >= t2) continue;
                        comp[u] = seed;
                        stack.Push(u);
                    }
                }

                if (members.Count < 4) continue;
                for (int k = 0; k < K; k++)
                {
                    var px = src[k];
                    long r = 0, g = 0, b = 0;
                    foreach (int q in members)
                    {
                        r += px[q].r;
                        g += px[q].g;
                        b += px[q].b;
                    }

                    var c = new Color32((byte)((r + members.Count / 2) / members.Count), (byte)((g + members.Count / 2) / members.Count), (byte)((b + members.Count / 2) / members.Count), 255);
                    foreach (int q in members)
                    {
                        if (k == 0 && (px[q].r != c.r || px[q].g != c.g || px[q].b != c.b)) changed++;
                        px[q] = new Color32(c.r, c.g, c.b, px[q].a);
                    }
                }
            }

            return changed;
        }


        /// <summary>なだらかなグラデーションとみなす、ぼかした色の傾き (ΔE / 画素) の範囲。</summary>
        const float GentleLo = 0.02f, GentleHi = 1f;
        const int GentleRadius = 7, GentleStep = 4;
        /// <summary>
        /// なだらかなグラデーションの画素が、不透明な画素のこの割合以上の絵 (背景画など、広いグラデーションが大半) だけ守る。
        /// 陰影の範囲が狭い絵 (衣装・小物) では、揺れを均した方が容量・画質ともに良いことが多いため。
        /// </summary>
        const float GentleShare = 0.6f;
        /// <summary>直前の GentleGradients で求めた、なだらかなグラデーションの画素の割合 (ログ用)。</summary>
        internal static float LastGentleShare;

        /// <summary>
        /// なだらかなグラデーションの画素 (画像の最適加工で均さない所): 色違いごとに L*a*b* を 15 × 15 でぼかし、±4 画素の差から傾きを求め、
        /// どれかの色違いの傾きが範囲 (GentleLo〜GentleHi) にあり、どの色違いも範囲を超えない (輪郭・模様の近くでない) 不透明な画素。
        /// そうした画素が少ない絵では null (守らない)。
        /// こうした所の細かな揺れはディザの役をしていて、均すとパレットの色の段がそのまま出て、境目の線 (バンディング) になる。
        /// 平らな所 (傾きがほぼ無い) は均しても段にならないので均す。
        /// </summary>
        /// <summary>
        /// 半調にする画素: なだらかなグラデーションの多い絵 (GentleGradients) のとき、不透明で、となりとの色の差が
        /// HalftoneEdgeDE 以下の画素 (輪郭・模様は混ぜない)。X は乗算済み RGBA (色違いごと)。当てはまらなければ null。
        /// </summary>
        static bool[] HalftoneMask(float[] X, float[] gw, int w, int h, int K, int[] piece, float gentleShare, System.Text.StringBuilder log)
        {
            int n = w * h, DR = K * 4;
            var mask = new bool[n];
            var lab = new float[K][];
            var opq = new bool[n];
            for (int k = 0; k < K; k++)
            {
                var l = lab[k] = new float[n * 3];
                int kk = k;
                System.Threading.Tasks.Parallel.For(0, n, p =>
                {
                    int o = p * DR + kk * 4;
                    float a = X[o + 3], ia = a > 1e-4f ? 1f / a : 0f;
                    DiceLayout.ToLab(Mathf.Clamp01(X[o] * ia), Mathf.Clamp01(X[o + 1] * ia), Mathf.Clamp01(X[o + 2] * ia), out l[p * 3], out l[p * 3 + 1], out l[p * 3 + 2]);
                });
            }

            int cnt = 0, op = 0;
            float e2 = HalftoneEdgeDE * HalftoneEdgeDE;
            bool Care(int p, int k) => gw == null || gw[p * K + k] > 1e-5f;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    bool ok = true, any = false;
                    for (int k = 0; k < K && ok; k++)
                    {
                        if (!Care(p, k)) continue;
                        any = true;
                        ok = X[p * DR + k * 4 + 3] >= 0.98f;
                    }

                    if (!ok || !any) continue;
                    op++;
                    for (int k = 0; k < K && ok; k++)
                    {
                        if (!Care(p, k)) continue;
                        var l = lab[k];
                        foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                        {
                            int qx = x + dx, qy = y + dy;
                            if (qx < 0 || qy < 0 || qx >= w || qy >= h) continue;
                            int q = qy * w + qx;
                            if (piece != null && piece[q] != piece[p]) continue;
                            float a = l[p * 3] - l[q * 3], b = l[p * 3 + 1] - l[q * 3 + 1], c = l[p * 3 + 2] - l[q * 3 + 2];
                            if (a * a + b * b + c * c > e2)
                            {
                                ok = false;
                                break;
                            }
                        }
                    }

                    if (!ok) continue;
                    mask[p] = true;
                    cnt++;
                }

            log?.AppendLine($"  halftone index: gentle gradients {gentleShare * 100:F0} %, {cnt * 100f / Math.Max(1, op):F0} % of opaque pixels");
            return mask;
        }

        /// <summary>なだらかなグラデーションの多い絵か (GentleGradients の割合が GentleShare 以上)。割合を share に返す。</summary>
        internal static bool IsGentleImage(Color32[][] src, int w, int h, out float share)
        {
            float keep = LastGentleShare;
            bool r = GentleGradients(src, w, h) != null;
            share = LastGentleShare;
            LastGentleShare = keep;
            return r;
        }

        static bool[] GentleGradients(Color32[][] src, int w, int h)
        {
            int K = src.Length, n = w * h;
            var gmax = new float[n];
            var opaque = new bool[n];
            for (int i = 0; i < n; i++) opaque[i] = true;
            int r = GentleRadius, d = GentleStep;
            for (int k = 0; k < K; k++)
            {
                var px = src[k];
                var lab = new float[n * 3];
                System.Threading.Tasks.Parallel.For(0, n, i =>
                {
                    var c = px[i];
                    if (c.a < 250) opaque[i] = false;
                    DiceLayout.ToLab(c.r / 255f, c.g / 255f, c.b / 255f, out lab[i * 3], out lab[i * 3 + 1], out lab[i * 3 + 2]);
                });
                // 箱でぼかす (横・縦。端は端の画素をくり返す)
                var tmp = new float[n * 3];
                var blur = new float[n * 3];
                System.Threading.Tasks.Parallel.For(0, h, y =>
                {
                    for (int x = 0; x < w; x++)
                        for (int c = 0; c < 3; c++)
                        {
                            float s = 0;
                            for (int t = -r; t <= r; t++) s += lab[(y * w + Math.Min(w - 1, Math.Max(0, x + t))) * 3 + c];
                            tmp[(y * w + x) * 3 + c] = s / (2 * r + 1);
                        }
                });
                System.Threading.Tasks.Parallel.For(0, h, y =>
                {
                    for (int x = 0; x < w; x++)
                        for (int c = 0; c < 3; c++)
                        {
                            float s = 0;
                            for (int t = -r; t <= r; t++) s += tmp[(Math.Min(h - 1, Math.Max(0, y + t)) * w + x) * 3 + c];
                            blur[(y * w + x) * 3 + c] = s / (2 * r + 1);
                        }
                });
                System.Threading.Tasks.Parallel.For(0, h, y =>
                {
                    int y0 = Math.Max(0, y - d), y1 = Math.Min(h - 1, y + d);
                    for (int x = 0; x < w; x++)
                    {
                        int x0 = Math.Max(0, x - d), x1 = Math.Min(w - 1, x + d);
                        float g2 = 0;
                        for (int c = 0; c < 3; c++)
                        {
                            float gx = (blur[(y * w + x1) * 3 + c] - blur[(y * w + x0) * 3 + c]) / Math.Max(1, x1 - x0);
                            float gy = (blur[(y1 * w + x) * 3 + c] - blur[(y0 * w + x) * 3 + c]) / Math.Max(1, y1 - y0);
                            g2 += gx * gx + gy * gy;
                        }

                        float g = (float)Math.Sqrt(g2);
                        int i = y * w + x;
                        if (g > gmax[i]) gmax[i] = g;
                    }
                });
            }

            var keep = new bool[n];
            int kept = 0, op = 0;
            for (int i = 0; i < n; i++)
            {
                keep[i] = opaque[i] && gmax[i] >= GentleLo && gmax[i] <= GentleHi;
                if (keep[i]) kept++;
                if (opaque[i]) op++;
            }

            LastGentleShare = op > 0 ? kept / (float)op : 0;
            return LastGentleShare >= GentleShare ? keep : null;
        }

        static Color32[][] OptimizeImages(Color32[][] src, int w, int h, float strength, bool symmetrize)
        {
            int K = src.Length, n = w * h;
            var keep = GentleGradients(src, w, h);
            float sigma = 0.015f + 0.1f * strength;
            int iters = 1 + Mathf.RoundToInt(2 * strength);
            var f = new float[K][];
            for (int k = 0; k < K; k++)
            {
                f[k] = new float[n * 4];
                for (int i = 0; i < n; i++)
                {
                    var c = src[k][i];
                    float a = c.a / 255f;
                    f[k][i * 4] = c.r / 255f * a;
                    f[k][i * 4 + 1] = c.g / 255f * a;
                    f[k][i * 4 + 2] = c.b / 255f * a;
                    f[k][i * 4 + 3] = a;
                }
            }

            float Diff(float[][] g, int p, int q)
            {
                float m = 0;
                for (int k = 0; k < K; k++)
                    for (int c = 0; c < 4; c++)
                        m = Math.Max(m, Math.Abs(g[k][p * 4 + c] - g[k][q * 4 + c]));
                return m;
            }

            for (int it = 0; it < iters + 1; it++)
            {
                bool flatten = it == iters;
                var g = f.Select(a => (float[])a.Clone()).ToArray();
                System.Threading.Tasks.Parallel.For(0, h, y =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        int p = y * w + x;
                        bool any = false;
                        for (int k = 0; k < K && !any; k++) any = f[k][p * 4 + 3] > 0;
                        if (!any) continue;
                        if (keep != null && keep[p]) continue; // なだらかなグラデーションの揺れは残す (ディザの役)
                        double ws = 0;
                        var acc = new double[K * 3];
                        var sa = new double[K]; // 重みを付けた不透明度の和 (色違いごと)
                        bool allNear = true;
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int qx = x + dx, qy = y + dy;
                                if (qx < 0 || qy < 0 || qx >= w || qy >= h) continue;
                                int q = qy * w + qx;
                                float d = Diff(f, p, q);
                                if (flatten)
                                {
                                    if (d > sigma * 0.5f) allNear = false;
                                    if (d > sigma) continue;
                                }

                                double wt = flatten ? 1 : Math.Exp(-(d / sigma) * (d / sigma));
                                if (wt < 1e-3) continue;
                                // 色は不透明度で重みを付けて混ぜ (乗算済みの和)、元の不透明度に掛け直す
                                for (int k = 0; k < K; k++)
                                {
                                    float a = f[k][q * 4 + 3];
                                    if (a <= 0) continue;
                                    for (int c = 0; c < 3; c++) acc[k * 3 + c] += wt * f[k][q * 4 + c];
                                    sa[k] += wt * a;
                                }

                                ws += wt;
                            }

                        if (flatten && !allNear) continue;
                        if (ws <= 0) continue;
                        for (int k = 0; k < K; k++)
                        {
                            float a = f[k][p * 4 + 3];
                            if (a <= 0 || sa[k] <= 0) continue;
                            // 近い画素の (乗算済みの) 平均を、この画素の不透明度に合わせる
                            for (int c = 0; c < 3; c++) g[k][p * 4 + c] = (float)(acc[k * 3 + c] / sa[k] * a);
                        }
                    }
                });
                f = g;
            }

            if (symmetrize)
            {
                float symTol = 0.01f + 0.04f * strength;
                foreach (bool vert in new[] { true, false })
                {
                    var m = MirrorDetector.DetectAxis(src, w, h, vert);
                    if (m.score < MinMirrorScore) continue;
                    int S = m.sum; // 画素 i の相手 = S − i
                    int len = vert ? w : h, other = vert ? h : w;
                    for (int i = 0; 2 * i < S; i++)
                    {
                        int j = S - i;
                        if (i < 0 || j >= len || i == j) continue;
                        for (int o = 0; o < other; o++)
                        {
                            int p1 = vert ? o * w + i : i * w + o, p2 = vert ? o * w + j : j * w + o;
                            bool near = true;
                            for (int k = 0; k < K && near; k++)
                                for (int c = 0; c < 4 && near; c++)
                                    near = Math.Abs(f[k][p1 * 4 + c] - f[k][p2 * 4 + c]) <= (c == 3 ? 1.5f / 255f : symTol);
                            if (!near) continue;
                            for (int k = 0; k < K; k++)
                            {
                                float a1 = f[k][p1 * 4 + 3], a2 = f[k][p2 * 4 + 3];
                                if (a1 + a2 <= 0) continue;
                                for (int c = 0; c < 3; c++)
                                {
                                    // 色は不透明度で重みを付けて平均し、それぞれの不透明度に掛け直す
                                    float col = (f[k][p1 * 4 + c] + f[k][p2 * 4 + c]) / (a1 + a2);
                                    f[k][p1 * 4 + c] = col * a1;
                                    f[k][p2 * 4 + c] = col * a2;
                                }
                            }
                        }
                    }
                }
            }

            var res = new Color32[K][];
            for (int k = 0; k < K; k++)
            {
                res[k] = new Color32[n];
                for (int i = 0; i < n; i++)
                {
                    float a = f[k][i * 4 + 3];
                    if (a <= 0)
                    {
                        res[k][i] = src[k][i];
                        continue;
                    }

                    res[k][i] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(f[k][i * 4] / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(f[k][i * 4 + 1] / a * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(f[k][i * 4 + 2] / a * 255f), 0, 255), src[k][i].a);
                }
            }

            return res;
        }
    }
}
