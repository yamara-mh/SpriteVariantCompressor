using System;
using AOT;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>テクセルを、描いた結果が元の絵と waifu2x の絵に合うように直す計算 (DetailSource.Fit) の Burst 版。色は乗算済み RGBA。</summary>
    [BurstCompile(CompileSynchronously = true)]
    internal static unsafe class DetailFitBurst
    {
        internal struct Ctx
        {
            public float4* f, t, corr, lo, hi; // 元の絵 (hw × hh)、テクセル (TW × TH。まわり 1 つ込み)、作業用 (テクセルと同じ大きさ)
            public float* wsum;
            public Color32* up;                // waifu2x の 2 倍の絵 (null = 使わない)
            public int hw, hh, TW, TH, rounds;
            public double ox, oy, ux, uy;      // 範囲の左下 (元の画素) と、元の 1 画素あたりのテクセル数
            public float hint;
            public bool fsr, fsr2, clamp;      // 等倍・2 倍の表示を FSR 1 (EASU) で描くとみなす
        }

        internal static readonly FunctionPointer<BurstOps.Kernel> FitF = BurstOps.Compile(Fit);

        static float4 At(in Ctx c, int q, float fu, float fv) =>
            math.lerp(math.lerp(c.t[q], c.t[q + 1], fu), math.lerp(c.t[q + c.TW], c.t[q + c.TW + 1], fu), fv);

        static void Add(in Ctx c, int q, float fu, float fv, float w, float4 e)
        {
            float a = (1 - fu) * (1 - fv) * w, b = fu * (1 - fv) * w, d = (1 - fu) * fv * w, g = fu * fv * w;
            c.wsum[q] += a;
            c.wsum[q + 1] += b;
            c.wsum[q + c.TW] += d;
            c.wsum[q + c.TW + 1] += g;
            c.corr[q] += e * a;
            c.corr[q + 1] += e * b;
            c.corr[q + c.TW] += e * d;
            c.corr[q + c.TW + 1] += e * g;
        }

        static float4 To4(Color32 p) => new float4(p.r, p.g, p.b, p.a) / 255f;

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Fit(void* ctx, int _)
        {
            ref var c = ref *(Ctx*)ctx;
            int hw = c.hw, hh = c.hh, TW = c.TW, TH = c.TH, n = TW * TH;
            double ox = c.ox, oy = c.oy, ux = c.ux, uy = c.uy;
            int px0 = math.max(0, (int)math.floor(ox - 1 / ux)), px1 = math.min(hw, (int)math.ceil(ox + (TW - 1) / ux) + 1);
            int py0 = math.max(0, (int)math.floor(oy - 1 / uy)), py1 = math.min(hh, (int)math.ceil(oy + (TH - 1) / uy) + 1);

            // 元の絵の近く (テクセルが覆う範囲とそのとなり 1 画素) と拡大した絵の色の範囲。これを超えて強めない
            // (暗い線が真っ黒に、白い縁が真っ白になり、拡大して見ると線が元より濃くなる)
            for (int j = 0; j < TH; j++)
                for (int i = 0; i < TW; i++)
                {
                    int ax = math.max(0, (int)math.floor(ox + (i - 1) / ux)), bx = math.min(hw - 1, (int)math.ceil(ox + i / ux) - 1);
                    int ay = math.max(0, (int)math.floor(oy + (j - 1) / uy)), by = math.min(hh - 1, (int)math.ceil(oy + j / uy) - 1);
                    float4 lo = 1, hi = 0;
                    for (int y = ay; y <= by; y++)
                        for (int x = ax; x <= bx; x++)
                        {
                            lo = math.min(lo, c.f[y * hw + x]);
                            hi = math.max(hi, c.f[y * hw + x]);
                        }

                    if (c.up != null)
                    {
                        int x = math.clamp((int)((ox + (i - 0.5) / ux) * 2), 1, 2 * hw - 2), y = math.clamp((int)((oy + (j - 0.5) / uy) * 2), 1, 2 * hh - 2);
                        for (int v = y - 1; v <= y + 1; v++)
                            for (int u = x - 1; u <= x + 1; u++)
                            {
                                var p = To4(c.up[v * 2 * hw + u]);
                                lo = math.min(lo, p);
                                hi = math.max(hi, p);
                            }
                    }

                    c.lo[j * TW + i] = lo;
                    c.hi[j * TW + i] = hi;
                }

            // 元の画素 1 つの重み = 1 − hint、拡大した絵の画素 1 つの重み = hint ÷ 4
            float w1 = c.up != null ? 1 - c.hint : 1, w2 = c.hint / 4;
            for (int it = 0; it < c.rounds; it++)
            {
                for (int q = 0; q < n; q++)
                {
                    c.corr[q] = 0;
                    c.wsum[q] = 0;
                }

                for (int py = py0; py < py1; py++)
                {
                    double v = (py + 0.5 - oy) * uy + 0.5; // 周りの 1 テクセルの分 (+1) と中心 (−0.5)
                    int j = (int)math.floor(v);
                    if (j < 0 || j + 1 >= TH) continue;
                    for (int px = px0; px < px1; px++)
                    {
                        double u = (px + 0.5 - ox) * ux + 0.5;
                        int i = (int)math.floor(u);
                        if (i < 0 || i + 1 >= TW) continue;
                        float fu = (float)(u - i), fv = (float)(v - j);
                        int q = j * TW + i;
                        Add(c, q, fu, fv, w1, c.f[py * hw + px] - (c.fsr ? EasuBurst.At(c.t, TW, TH, i, j, fu, fv) : At(c, q, fu, fv)));
                    }
                }

                if (c.up != null)
                    for (int py = 2 * py0; py < 2 * py1; py++)
                    {
                        double v = ((py + 0.5) / 2 - oy) * uy + 0.5;
                        int j = (int)math.floor(v);
                        if (j < 0 || j + 1 >= TH) continue;
                        for (int px = 2 * px0; px < 2 * px1; px++)
                        {
                            double u = ((px + 0.5) / 2 - ox) * ux + 0.5;
                            int i = (int)math.floor(u);
                            if (i < 0 || i + 1 >= TW) continue;
                            float fu = (float)(u - i), fv = (float)(v - j);
                            int q = j * TW + i;
                            Add(c, q, fu, fv, w2, To4(c.up[py * 2 * hw + px]) - (c.fsr2 ? EasuBurst.At(c.t, TW, TH, i, j, fu, fv) : At(c, q, fu, fv)));
                        }
                    }

                for (int q = 0; q < n; q++)
                {
                    float4 t = c.t[q];
                    if (c.wsum[q] < 1e-3f || t.w < 0.5f / 255f) continue;
                    float4 v = t + c.corr[q] / c.wsum[q];
                    // 不透明な所・透明な所の不透明度は変えない
                    float a = t.w < 0.999f ? math.clamp(v.w, 1f / 255f, 0.998f) : t.w;
                    if (c.clamp) v = math.select(v, math.clamp(v, c.lo[q] - 0.02f, c.hi[q] + 0.02f), c.lo[q] <= c.hi[q]);
                    c.t[q] = new float4(math.clamp(v.xyz, 0, a), a);
                }
            }
        }
    }
}
