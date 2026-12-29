using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using DL = SpriteVariantCompressor.Editor.SpriteVariantBuilder.DiceLayout;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// ブロックごとに、記録のしかた (横・縦それぞれを拡大するか) を、実際に圧縮してみて選ぶ。
    /// 1 回目のパレットで候補をすべてインデックスにし、ASTC に圧縮・展開して描き戻し、「容量 + 誤差 ÷ 基準 (magnifyLambda)」が
    /// 一番小さいものにする。横に続くブロックは、同じしかたなら 1 つの区間にまとめる (のりしろと四角形が減る)。
    /// </summary>
    internal static class ResolutionPick
    {
        /// <summary>1 つのブロック (1 回目の区間を、ブロックの境目で切ったもの)。</summary>
        internal struct Chunk
        {
            public int x0, y0, w, h, run; // run = 続いている区間の番号
            public double measured;       // 1 回目を描き戻した誤差
            public double gain;           // 拡大したときに減る誤差の見積もり (ふつうの拡大記録の判断と同じもの)
        }

        /// <summary>記録のしかた。du = 横の解像度、dv = 縦の解像度。</summary>
        struct Way
        {
            public float du, dv;

            public (int tw, int th) Size(int w, int h, int fb) => (DL.Texels(w, du, fb), DL.Texels(h, dv, fb));
        }

        sealed class Trial
        {
            public int way, tw, th, ax, ay;
            public double plain, coded; // 誤差: 圧縮なし・圧縮して展開
            public float[][] tex;       // 色違いごと
        }

        /// <summary>誤差の重みの上限。</summary>
        const double MaxWeight = 4;

        const int BatchChunks = 48, AtlasWidth = 1024;

        /// <summary>記録のしかたを選ぶ。戻り値は、等倍以外にする区間。</summary>
        internal static List<DL.Pick> Choose(List<Chunk> chunks, Color32[][] work, int w, int h, SpriteVariantBuildSettings s, MeasuredRefine.Feedback f,
            int fb, float bpp, float fade, StringBuilder log)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var res = new List<DL.Pick>();
            if (chunks.Count == 0) return null;
            int K = work.Length, B = f.block;
            var pm = DL.Premultiplied(work, w, h);
            double gainBytes = 1 / Math.Max(1e-6, s.magnifyLambda), quad = SpriteVariantBuilder.SpriteQuadBytes;
            double Bytes(double tw, double th) => tw * th * bpp / 8;

            // ---- 候補
            var up = s.MagnifyFactorFor(B);
            var ways = new List<Way> { new Way { du = 1, dv = 1 } };
            // 縮小は、縮小記録 (許容色変化量で決める) に任せる
            ways.Add(new Way { du = up, dv = 1 });
            ways.Add(new Way { du = 1, dv = up });
            int both = ways.Count;
            ways.Add(new Way { du = up, dv = up });

            var trials = new List<Trial>[chunks.Count];
            var som = f.palette != null ? PaletteSom(f.palette, f.paletteGrid, K) : null;
            if (som == null) return null;
            int tried = 0;
            for (int from = 0; from < chunks.Count; from += BatchChunks)
            {
                int to = Math.Min(chunks.Count, from + BatchChunks);
                Parallel.For(from, to, ci =>
                {
                    var c = chunks[ci];
                    var list = trials[ci] = new List<Trial>();
                    double limit = Bytes(DL.CellSize(c.w, fb), DL.CellSize(c.h, fb)) + Math.Max(c.measured, c.gain) * gainBytes + quad;
                    void Try(int wi)
                    {
                        var way = ways[wi];
                        var (tw, th) = way.Size(c.w, c.h, fb);
                        if (tw < 1 || th < 1 || tw > DL.MaxTexels || th > DL.MaxTexels || tw > AtlasWidth - 2) return;
                        // 続くブロックとまとめれば、のりしろはほとんど無くなるので、その分は数えずに見込みのないものを落とす
                        double area = (double)tw * th;
                        if (wi != 0 && Bytes(area, 1) >= limit) return;
                        var t = new Trial { way = wi, tw = tw, th = th };
                        t.tex = DL.TrialTexels(pm, w, h, c.x0, c.y0, c.w, c.h, tw, th);
                        t.plain = Error(pm, w, h, c, t, t.tex, fade);
                        if (wi == 0 || Bytes(area, 1) + t.plain * gainBytes < limit) list.Add(t);
                    }

                    for (int i = 0; i < ways.Count; i++) Try(i);
                });

                // 棚に並べて、いちどに圧縮する
                int x = 0, y = 0, row = 0;
                for (int ci = from; ci < to; ci++)
                    foreach (var t in trials[ci])
                    {
                        int cw = (t.tw + 2 + fb - 1) / fb * fb, ch = (t.th + 2 + fb - 1) / fb * fb;
                        if (x + cw > AtlasWidth / fb * fb)
                        {
                            x = 0;
                            y += row;
                            row = 0;
                        }

                        (t.ax, t.ay) = (x, y);
                        x += cw;
                        row = Math.Max(row, ch);
                        tried++;
                    }

                int aw = AtlasWidth / fb * fb, ah = y + row;
                var index = Encode(trials, from, to, aw, ah, som, K);
                var dec = TextureUtil.CompressAndDecodeCore(index, aw, ah, SVCFormats.ToTextureFormat(s.indexBlock), Math.Min(50, s.compressionQuality), out _, out _);
                if (dec == null) return null;
                Parallel.For(from, to, ci =>
                {
                    foreach (var t in trials[ci])
                    {
                        Decode(dec, aw, t, f.palette, f.paletteGrid, s.snapPaletteCoords, t.tex);
                        t.coded = Error(pm, w, h, chunks[ci], t, t.tex, fade);
                        t.tex = null;
                    }
                });
            }

            // 本番の圧縮はブロックごとに何通りも試すので、ここでの 1 回の圧縮より崩れにくい。等倍のブロックで比べて、崩れの見積もりを合わせる
            double real = 0, sim = 0;
            for (int i = 0; i < chunks.Count; i++)
            {
                real += chunks[i].measured;
                sim += trials[i][0].coded;
            }

            double ratio = sim > 0 ? Math.Max(0.25, Math.Min(1, real / sim)) : 1;
            foreach (var l in trials)
                foreach (var t in l) t.coded = Math.Min(t.coded, t.plain) + Math.Max(0, t.coded - t.plain) * ratio;

            // 拡大の損得は、ふつうの拡大記録の判断と同じになるように、ブロックごとに誤差の重みを合わせる
            // (まわりの崩れたまとまりを見込むので、そのブロックだけの誤差の減りより重い)
            var weight = new double[chunks.Count];
            for (int i = 0; i < chunks.Count; i++)
            {
                var m = trials[i].FirstOrDefault(t => t.way == both);
                double cut = m == null ? 0 : trials[i][0].coded - m.coded;
                weight[i] = cut <= 0 ? 1 : Math.Max(1, Math.Min(MaxWeight, chunks[i].gain / cut));
            }

            // ---- 続くブロックごとに、分け方と記録のしかたを選ぶ (動的計画法)
            int nChunks = 0;
            double before = 0, after = 0;
            for (int a = 0; a < chunks.Count;)
            {
                int e = a + 1;
                while (e < chunks.Count && chunks[e].run == chunks[a].run) e++;
                int n = e - a;
                var cost = new double[n, ways.Count];
                for (int i = 0; i < n; i++)
                {
                    for (int k = 0; k < ways.Count; k++) cost[i, k] = double.PositiveInfinity;
                    foreach (var t in trials[a + i]) cost[i, t.way] = t.coded * gainBytes * weight[a + i];
                }

                var best = new double[n + 1];
                var prev = new (int i, int way)[n + 1];
                for (int j = 1; j <= n; j++)
                {
                    best[j] = double.PositiveInfinity;
                    for (int k = 0; k < ways.Count; k++)
                    {
                        double sum = 0;
                        for (int i = j - 1; i >= 0; i--)
                        {
                            sum += cost[i, k];
                            if (double.IsInfinity(sum)) break;
                            var (tw, th) = ways[k].Size(chunks[a + j - 1].x0 + chunks[a + j - 1].w - chunks[a + i].x0, chunks[a].h, fb);
                            if (tw > DL.MaxTexels || th > DL.MaxTexels) break;
                            double v = best[i] + sum + quad + Bytes(DL.CellSize(tw, fb), DL.CellSize(th, fb));
                            if (v >= best[j]) continue;
                            best[j] = v;
                            prev[j] = (i, k);
                        }
                    }
                }

                for (int i = 0; i < n; i++) before += cost[i, 0];
                before += quad + Bytes(DL.CellSize(chunks[e - 1].x0 + chunks[e - 1].w - chunks[a].x0, fb), DL.CellSize(chunks[a].h, fb));
                after += best[n];
                for (int j = n; j > 0; j = prev[j].i)
                {
                    var (i, k) = prev[j];
                    if (k == 0) continue;
                    int x0 = chunks[a + i].x0, pw = chunks[a + j - 1].x0 + chunks[a + j - 1].w - x0;
                    var (tw, th) = ways[k].Size(pw, chunks[a].h, fb);
                    res.Add(new DL.Pick { x0 = x0, y0 = chunks[a].y0, w = pw, h = chunks[a].h, ax = tw, ay = th });
                    nChunks += j - i;
                }

                a = e;
            }

            BurstOps.Return(pm);
            log?.AppendLine($"  layout: resolution pick: {nChunks} of {chunks.Count} blocks re-recorded as {res.Count} pieces, cost {before:F0} -> {after:F0} (tried {tried}, damage ×{ratio:0.##}, {clock.Elapsed.TotalSeconds:F1}s)");
            return res;
        }

        /// <summary>バイリニアで描き戻した色と、元の色の差 (MeasuredRefine の誤差と同じ数え方)。</summary>
        static unsafe double Error(float[][] pm, int w, int h, Chunk c, Trial t, float[][] tex, float fade)
        {
            double e = 0;
            int NX = t.tw + 2;
            var d = new float[c.w * c.h * 4];
            float sx = (float)t.tw / c.w, sy = (float)t.th / c.h; // のりしろ 1 テクセル込みの並びの中での位置
            for (int k = 0; k < pm.Length; k++)
                fixed (float* f = pm[k], tx = tex[k], pd = d)
                {
                    for (int y = 0; y < c.h; y++)
                        for (int x = 0; x < c.w; x++)
                        {
                            float u = (x + 0.5f) * sx + 0.5f, v = (y + 0.5f) * sy + 0.5f;
                            int i = Math.Min(Math.Max((int)(u + 1e-4f), 0), t.tw), j = Math.Min(Math.Max((int)(v + 1e-4f), 0), t.th);
                            float fx = u - i, fy = v - j;
                            float* a = tx + (j * NX + i) * 4, b = a + NX * 4, o = f + ((c.y0 + y) * w + c.x0 + x) * 4, r = pd + (y * c.w + x) * 4;
                            for (int q = 0; q < 4; q++)
                            {
                                r[q] = (a[q] * (1 - fx) + a[4 + q] * fx) * (1 - fy) + (b[q] * (1 - fx) + b[4 + q] * fx) * fy - o[q];
                                e += r[q] * r[q];
                            }
                        }

                    if (fade <= 0) continue;
                    for (int y = 0; y < c.h; y++)
                        for (int x = 0; x < c.w; x++)
                        {
                            float r = 0, g = 0, b = 0, a = 0;
                            int n = 0;
                            for (int yy = Math.Max(0, y - 1); yy <= Math.Min(c.h - 1, y + 1); yy++)
                                for (int xx = Math.Max(0, x - 1); xx <= Math.Min(c.w - 1, x + 1); xx++, n++)
                                {
                                    float* q = pd + (yy * c.w + xx) * 4;
                                    r += q[0];
                                    g += q[1];
                                    b += q[2];
                                    a += q[3];
                                }

                            e += fade * ((double)r * r + g * g + b * b + a * a) / (n * n);
                        }
                }

            return e;
        }

        // ------------------------------------------------------------------ パレットを通した色

        static Core.SomEmbedding PaletteSom(Color32[] palette, int G, int K)
        {
            if (G < 2 || palette.Length < G * G * K) return null;
            var som = new Core.SomEmbedding(G, K * 4) { Groups = K };
            for (int k = 0; k < K; k++)
                for (int i = 0; i < G * G; i++)
                {
                    var c = palette[k * G * G + i];
                    int o = i * K * 4 + k * 4;
                    som.Nodes[o] = c.r / 255f;
                    som.Nodes[o + 1] = c.g / 255f;
                    som.Nodes[o + 2] = c.b / 255f;
                    som.Nodes[o + 3] = c.a / 255f;
                }

            return som;
        }

        /// <summary>候補のテクセルをインデックスにして並べる。</summary>
        static Color32[] Encode(List<Trial>[] trials, int from, int to, int aw, int ah, Core.SomEmbedding som, int K)
        {
            var px = new Color32[aw * ah];
            var list = new List<(Trial t, int at)>();
            int count = 0;
            for (int ci = from; ci < to; ci++)
                foreach (var t in trials[ci])
                {
                    list.Add((t, count));
                    count += (t.tw + 2) * (t.th + 2);
                }

            var x = new float[count * K * 4];
            var uv = new float[count * 2];
            Parallel.ForEach(list, q =>
            {
                int n = (q.t.tw + 2) * (q.t.th + 2);
                for (int k = 0; k < K; k++)
                    for (int i = 0; i < n; i++)
                        for (int c = 0; c < 4; c++) x[((q.at + i) * K + k) * 4 + c] = q.t.tex[k][i * 4 + c];
            });
            som.Project(x, count, uv);
            float toByte = 255f / (som.G - 1);
            foreach (var (t, at) in list)
                for (int j = 0; j < t.th + 2; j++)
                    for (int i = 0; i < t.tw + 2; i++)
                    {
                        int q = at + j * (t.tw + 2) + i;
                        byte u = (byte)Mathf.Clamp(Mathf.RoundToInt(uv[q * 2] * toByte), 0, 255), v = (byte)Mathf.Clamp(Mathf.RoundToInt(uv[q * 2 + 1] * toByte), 0, 255);
                        px[(t.ay + j) * aw + t.ax + i] = new Color32(u, u, u, v);
                    }

            return px;
        }

        /// <summary>展開したインデックスを、シェーダーと同じ計算で色 (乗算済み) にする。</summary>
        static void Decode(Color32[] dec, int aw, Trial t, Color32[] palette, int G, bool snap, float[][] tex)
        {
            int NX = t.tw + 2;
            for (int j = 0; j < t.th + 2; j++)
                for (int i = 0; i < NX; i++)
                {
                    var p = dec[(t.ay + j) * aw + t.ax + i];
                    int o = (j * NX + i) * 4;
                    float u = p.r * (G - 1) / 255f, v = p.a * (G - 1) / 255f;
                    if (snap) (u, v) = (Mathf.Floor(u + 0.5f), Mathf.Floor(v + 0.5f));
                    int x0 = Math.Min((int)u, G - 2), y0 = Math.Min((int)v, G - 2);
                    float fx = u - x0, fy = v - y0, a00 = (1 - fx) * (1 - fy) / 255f, a10 = fx * (1 - fy) / 255f, a01 = (1 - fx) * fy / 255f, a11 = fx * fy / 255f;
                    for (int k = 0; k < tex.Length; k++)
                    {
                        int q = (k * G + y0) * G + x0;
                        Color32 c0 = palette[q], c1 = palette[q + 1], c2 = palette[q + G], c3 = palette[q + G + 1];
                        float a = Mathf.Clamp01(c0.a * a00 + c1.a * a10 + c2.a * a01 + c3.a * a11);
                        tex[k][o] = Math.Min(a, c0.r * a00 + c1.r * a10 + c2.r * a01 + c3.r * a11);
                        tex[k][o + 1] = Math.Min(a, c0.g * a00 + c1.g * a10 + c2.g * a01 + c3.g * a11);
                        tex[k][o + 2] = Math.Min(a, c0.b * a00 + c1.b * a10 + c2.b * a01 + c3.b * a11);
                        tex[k][o + 3] = a;
                    }
                }
        }
    }
}
