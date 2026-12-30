using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    // カラーシフトの「中間の見た目」: カラーシフトの許容誤差を少し超えただけのブロックは、基準の絵の方を色違いの間の見た目に描き換えて、色違い特有のブロックを無くす。
    public static partial class SpriteVariantBuilder
    {
        const int MiddleRounds = 5;      // 色違いごとの重みを変えて、中間の色を解き直す回数
        const int MiddlePhases = 3;      // 収まらないとき、一番合わない色違いを色違い特有に残して、残りだけで試し直す回数
        const int MiddleFeather = 4;     // 描き換えた所の外側へ、変化を薄めながら広げる幅 (画素)。境目に線が出ないように
        const float MiddlePower = 1.5f;  // 許容誤差に対して差の大きい色違いほど、次の回の重みを上げる強さ

        /// <summary>中間の見た目にしたブロックの、許してよい差。緩めるのは、もとの許容誤差 tol の分だけ (ノイズの分で広がった所は、もう緩い)。</summary>
        static float MiddleLimit(float allow, float tol, float loose) => loose < 1f ? allow * loose : Math.Max(tol * loose, allow);

        /// <summary>
        /// 色違い特有のブロックのうち、基準の絵を中間の見た目にすれば、基準の絵も含めて全部の色違いが、許容誤差 × loose に収まるものを探す。
        /// 見つけたブロックは own から外し、maps を解き直して、描き換えた基準の絵を返す (1 つも無ければ null)。
        /// rgb・al・truth = 色違いごとの色・不透明度・乗算済みの色。allow = ブロックごとの許容誤差 (ノイズの分を含む)、tol = もとの許容誤差、places = 描き換えたブロックの数、keep = 手直しで色違い特有にした所。
        /// </summary>
        static float[] MiddleBase(ShiftPlan plan, float[][] rgb, float[][] al, float[][] truth, float[][] allow, float tol, float loose, Func<int, bool[]> keep, int W, int H, int B, int gx, int gy,
            out int places, System.Text.StringBuilder log)
        {
            int K = rgb.Length, baseK = plan.baseK, G = gx * gy, nx = plan.nx, ny = plan.ny, white = plan.white ? nx * ny : 0;
            var A = rgb[baseK];
            var own = plan.own;
            var maps = plan.maps;
            float Limit(int k, int b) => MiddleLimit(allow[k][b], tol, loose);
            places = 0;

            var kept = Enumerable.Range(0, K).Select(keep).ToArray();
            // 描き換えるブロックで、中間の色に合わせる色違い (ビット)。0 = 描き換えない。基準の絵はいつも合わせる
            var act = new long[G];
            long all = 0;
            for (int k = 0; k < K; k++) if (k != baseK) all |= 1L << k;
            for (int b = 0; b < G; b++)
            {
                if (kept[baseK][b]) continue;
                bool any = false;
                long m = all;
                for (int k = 0; k < K; k++)
                {
                    if (k == baseK) continue;
                    if (kept[k][b]) m &= ~(1L << k);
                    else any |= own[k][b];
                }

                if (any) act[b] = m;
            }

            int before = own.Where(o => o != null).Sum(o => o.Count(v => v));
            if (act.All(m => m == 0)) return null;
            bool Shared(int k, int b, long[] act) => k == baseK || !own[k][b] || (act[b] >> k & 1) != 0; // 基準の絵を読んで描く所

            // 色違いごとの、ブロックの目立ち度。色違い特有の所は、元画像どおりに描けるものとする
            float[][] Scores(float[] a, long[] act)
            {
                var res = new float[K][];
                for (int k = 0; k < K; k++)
                {
                    var p = k == baseK ? (float[])a.Clone() : Predict(maps[k], nx, ny, a, W, H);
                    for (int i = 0; i < W * H; i++)
                        if (!Shared(k, i / W / B * gx + i % W / B, act)) (p[i * 3], p[i * 3 + 1], p[i * 3 + 2]) = (rgb[k][i * 3], rgb[k][i * 3 + 1], rgb[k][i * 3 + 2]);
                    var pa = al[k] == null ? null : al[baseK].Select((v, i) => Shared(k, i / W / B * gx + i % W / B, act) ? v : al[k][i]).ToArray();
                    res[k] = BlockScore(Flip.Map(truth[k], ToRgba(p, pa), W, H), W, H, B, gx, gy);
                }

                return res;
            }

            // 中間の色: 画素ごとに、色違いの重み weight (ブロックの間はなめらかにつなぐ) 付きの 2 乗誤差が一番小さい基準の色を解き、基準の色からの変化を返す
            float[] Solve(float[][] weight, long[] act)
            {
                var d = new float[A.Length];
                Parallel.For(0, H, y =>
                {
                    var w = new float[K];
                    var c0 = new float[3];
                    var e = new float[3];
                    var j = new float[9];
                    for (int x = 0; x < W; x++)
                    {
                        int i = y * W + x, o = i * 3;
                        if (act[y / B * gx + x / B] == 0 || al[baseK] != null && al[baseK][i] <= 0) continue;
                        // 重み: まわりの 4 ブロックの中心の値を混ぜる (描き換えないブロックは数えない)
                        float bx = (x + 0.5f) / B - 0.5f, by = (y + 0.5f) / B - 0.5f, sum = 0;
                        int x0 = Mathf.FloorToInt(bx), y0 = Mathf.FloorToInt(by);
                        Array.Clear(w, 0, K);
                        for (int q = 0; q < 4; q++)
                        {
                            int u = x0 + (q & 1), v = y0 + (q >> 1);
                            if (u < 0 || v < 0 || u >= gx || v >= gy || act[v * gx + u] == 0) continue;
                            float t = ((q & 1) == 0 ? x0 + 1 - bx : bx - x0) * ((q >> 1) == 0 ? y0 + 1 - by : by - y0);
                            sum += t;
                            for (int k = 0; k < K; k++) if (k == baseK || (act[v * gx + u] >> k & 1) != 0) w[k] += t * weight[k][v * gx + u];
                        }

                        if (sum <= 0) continue;
                        float r = A[o], g = A[o + 1], b = A[o + 2];
                        for (int it = 0; it < 3; it++)
                        {
                            // 正規方程式 (3 × 3)。基準の絵そのものの項は単位行列
                            float wb = w[baseK] / sum + 1e-3f;
                            float m00 = wb, m11 = wb, m22 = wb, m01 = 0, m02 = 0, m12 = 0, v0 = wb * (A[o] - r), v1 = wb * (A[o + 1] - g), v2 = wb * (A[o + 2] - b);
                            for (int k = 0; k < K; k++)
                            {
                                if (k == baseK || w[k] <= 0) continue;
                                float wk = w[k] / sum * (al[k] == null ? 1f : al[k][i]);
                                if (wk <= 0) continue;
                                (c0[0], c0[1], c0[2]) = (r * 255f, g * 255f, b * 255f);
                                SharedMap.Apply(maps[k], nx, nx, ny, 0, x + 0.5f, y + 0.5f, W, H, ref c0[0], ref c0[1], ref c0[2], white);
                                for (int c = 0; c < 3; c++) e[c] = rgb[k][o + c] - c0[c] / 255f;
                                const float D = 6f / 255f;
                                for (int q = 0; q < 3; q++)
                                {
                                    float now = q == 0 ? r : q == 1 ? g : b, step = now > 0.5f ? -D : D;
                                    float pr = (r + (q == 0 ? step : 0)) * 255f, pg = (g + (q == 1 ? step : 0)) * 255f, pb = (b + (q == 2 ? step : 0)) * 255f;
                                    SharedMap.Apply(maps[k], nx, nx, ny, 0, x + 0.5f, y + 0.5f, W, H, ref pr, ref pg, ref pb, white);
                                    (j[q * 3], j[q * 3 + 1], j[q * 3 + 2]) = ((pr - c0[0]) / 255f / step, (pg - c0[1]) / 255f / step, (pb - c0[2]) / 255f / step);
                                }

                                float Dot(int p, int q) => j[p * 3] * j[q * 3] + j[p * 3 + 1] * j[q * 3 + 1] + j[p * 3 + 2] * j[q * 3 + 2];
                                m00 += wk * Dot(0, 0);
                                m11 += wk * Dot(1, 1);
                                m22 += wk * Dot(2, 2);
                                m01 += wk * Dot(0, 1);
                                m02 += wk * Dot(0, 2);
                                m12 += wk * Dot(1, 2);
                                v0 += wk * (j[0] * e[0] + j[1] * e[1] + j[2] * e[2]);
                                v1 += wk * (j[3] * e[0] + j[4] * e[1] + j[5] * e[2]);
                                v2 += wk * (j[6] * e[0] + j[7] * e[1] + j[8] * e[2]);
                            }

                            float a00 = m11 * m22 - m12 * m12, a01 = m02 * m12 - m01 * m22, a02 = m01 * m12 - m02 * m11, det = m00 * a00 + m01 * a01 + m02 * a02;
                            if (det <= 1e-9f) break;
                            r = Mathf.Clamp01(r + (a00 * v0 + a01 * v1 + a02 * v2) / det);
                            g = Mathf.Clamp01(g + (a01 * v0 + (m00 * m22 - m02 * m02) * v1 + (m01 * m02 - m00 * m12) * v2) / det);
                            b = Mathf.Clamp01(b + (a02 * v0 + (m01 * m02 - m00 * m12) * v1 + (m00 * m11 - m01 * m01) * v2) / det);
                        }

                        (d[o], d[o + 1], d[o + 2]) = (r - A[o], g - A[o + 1], b - A[o + 2]);
                    }
                });
                return d;
            }

            // 基準の絵に変化 d を足す。描き換えないブロックの縁には、となりの変化を薄めながら広げる
            float[] Add(float[] d, long[] act)
            {
                var a = (float[])A.Clone();
                Parallel.For(0, H, y =>
                {
                    for (int x = 0; x < W; x++)
                    {
                        int bx = x / B, by = y / B, o = (y * W + x) * 3, from = o;
                        float t = 1f;
                        if (act[by * gx + bx] == 0)
                        {
                            float near = MiddleFeather;
                            for (int v = Math.Max(0, by - 1); v <= Math.Min(gy - 1, by + 1); v++)
                                for (int u = Math.Max(0, bx - 1); u <= Math.Min(gx - 1, bx + 1); u++)
                                {
                                    if (act[v * gx + u] == 0) continue;
                                    int px = Mathf.Clamp(x, u * B, Math.Min(W, (u + 1) * B) - 1), py = Mathf.Clamp(y, v * B, Math.Min(H, (v + 1) * B) - 1);
                                    float far = Mathf.Sqrt((px - x) * (px - x) + (py - y) * (py - y));
                                    if (far >= near) continue;
                                    near = far;
                                    from = (py * W + px) * 3;
                                }

                            if (near >= MiddleFeather) continue;
                            t = 1f - near / MiddleFeather;
                        }

                        for (int c = 0; c < 3; c++) a[o + c] = Mathf.Clamp01(A[o + c] + d[from + c] * t);
                    }
                });
                return a;
            }

            var found = new long[G];
            var foundW = Enumerable.Range(0, K).Select(_ => Enumerable.Repeat(1f, G).ToArray()).ToArray();
            for (int phase = 0; phase < MiddlePhases && act.Any(m => m != 0); phase++)
            {
                var weight = Enumerable.Range(0, K).Select(_ => Enumerable.Repeat(1f, G).ToArray()).ToArray();
                var best = Enumerable.Repeat(float.MaxValue, G).ToArray();
                var worst = new int[G]; // 一番よかった回で、一番合わなかった色違い特有のブロック
                for (int round = 0; round < MiddleRounds; round++)
                {
                    // 見つかった所はその重みのまま入れておき、となりとのつながりも含めて比べる
                    var now = act.Select((m, b) => m != 0 ? m : found[b]).ToArray();
                    var w = weight.Select((v, k) => v.Select((t, b) => act[b] != 0 ? t : foundW[k][b]).ToArray()).ToArray();
                    var score = Scores(Add(Solve(w, now), now), now);
                    for (int b = 0; b < G; b++)
                    {
                        if (act[b] == 0) continue;
                        float top = 0, topOwn = 0, mean = 0;
                        int bad = -1, n = 0;
                        for (int k = 0; k < K; k++)
                        {
                            if (k != baseK && (act[b] >> k & 1) == 0) continue;
                            float v = score[k][b] / Limit(k, b);
                            top = Math.Max(top, v);
                            mean += v;
                            n++;
                            if (k == baseK || !own[k][b] || v <= topOwn) continue;
                            (topOwn, bad) = (v, k);
                        }

                        if (top < best[b])
                        {
                            (best[b], worst[b]) = (top, bad);
                            if (top <= 1f)
                            {
                                found[b] = act[b];
                                for (int k = 0; k < K; k++) foundW[k][b] = weight[k][b];
                            }
                        }

                        mean = Math.Max(1e-4f, mean / n);
                        for (int k = 0; k < K; k++)
                            if (k == baseK || (act[b] >> k & 1) != 0) weight[k][b] = Mathf.Clamp(weight[k][b] * Mathf.Pow(Math.Max(0.05f, score[k][b] / Limit(k, b) / mean), MiddlePower), 0.01f, 100f);
                    }
                }

                for (int b = 0; b < G; b++)
                {
                    if (act[b] == 0) continue;
                    long rest = found[b] != 0 || worst[b] < 0 ? 0 : act[b] & ~(1L << worst[b]);
                    act[b] = Enumerable.Range(0, K).Any(k => k != baseK && (rest >> k & 1) != 0 && own[k][b]) ? rest : 0;
                }
            }

            // 確かめ: 見つかった所だけを描き換え、地図も解き直して、まだ収まっていない所を元に戻す
            var maps0 = maps;
            var score0 = Scores(A, new long[G]);
            float[] made = null;
            for (int round = 0; round < 6; round++)
            {
                if (found.All(m => m == 0)) break;
                maps = maps0;
                made = Add(Solve(foundW, found), found);
                maps = maps0.Select((m, k) =>
                {
                    if (k == baseK) return null;
                    var skip = MaskOf(own[k].Select((v, b) => v && (found[b] >> k & 1) == 0).ToArray(), gx, B, W, H);
                    var w = FitWeight(skip, al[baseK], al[k]);
                    return KeepContrast(FitMap(made, rgb[k], w, W, H, nx, ny, plan.white), made, rgb[k], w, W, H, nx, ny, plan.white);
                }).ToArray();
                var score = Scores(made, found);
                var back = new bool[G];
                for (int b = 0; b < G; b++)
                    for (int k = 0; k < K; k++)
                    {
                        if (found[b] != 0)
                        {
                            back[b] |= Shared(k, b, found) && score[k][b] > Limit(k, b) * 1.02f;
                            continue;
                        }

                        // 描き換えていないブロックが、となりの描き換えのせいで悪くなった
                        if (!Shared(k, b, found) || score[k][b] <= Math.Max(Limit(k, b), score0[k][b] * 1.05f)) continue;
                        for (int v = Math.Max(0, b / gx - 1); v <= Math.Min(gy - 1, b / gx + 1); v++)
                            for (int u = Math.Max(0, b % gx - 1); u <= Math.Min(gx - 1, b % gx + 1); u++) back[v * gx + u] = true;
                    }

                bool changed = false;
                for (int b = 0; b < G; b++)
                    if (back[b] && found[b] != 0)
                    {
                        found[b] = 0;
                        changed = true;
                    }

                if (!changed) break;
                made = null;
            }

            if (made == null) return null;
            for (int k = 0; k < K; k++)
                if (k != baseK)
                    for (int b = 0; b < G; b++) if ((found[b] >> k & 1) != 0) own[k][b] = false;
            plan.maps = maps;
            plan.count = own.Where(o => o != null).Sum(o => o.Count(v => v));
            places = found.Count(m => m != 0);
            log.AppendLine($"  middle look (up to {tol * loose * 100:F1} %): {places} places redrawn in the base image, own blocks {before} -> {plan.count}");
            return made;
        }
    }
}
