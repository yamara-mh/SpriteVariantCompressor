using System;
using System.Collections.Generic;
using AOT;
using Unity.Burst;
using Unity.Mathematics;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// FLIP (Andersson ほか 2020 "FLIP: A Difference Evaluator for Alternating Images"、LDR): 2 枚の絵を同じ場所で切り替えて見たときに気づく差 (0 = 同じ〜1)。
    /// 目の解像度で見えない細かさを落としてから色の差をとり、輪郭・点の違いがある所を強める。
    /// 画素の位置のわずかな違い・ごく弱いぼけのような「数字では大きいが見えない差」を PSNR・SSIM ほど重く見ない。
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal static unsafe class Flip
    {
        /// <summary>視野 1 度あたりの画素数 (元画像の 1 画素を画面の 1 画素で、4K・幅 0.7 m の画面を 0.7 m から見たとき)。論文の既定。</summary>
        const double Ppd = 67.0;

        const float Qc = 0.7f, Pc = 0.4f, Pt = 0.95f;

        // 線形 sRGB → XYZ (D65)
        static readonly double[] M =
        {
            10135552.0 / 24577794, 8788810.0 / 24577794, 4435075.0 / 24577794,
            2613072.0 / 12288897, 8788810.0 / 12288897, 887015.0 / 12288897,
            1425312.0 / 73733382, 8788810.0 / 73733382, 70074185.0 / 73733382,
        };

        static readonly double[] Mi = Invert(M);
        static readonly double[] White = { M[0] + M[1] + M[2], M[3] + M[4] + M[5], M[6] + M[7] + M[8] };
        static readonly double CMax = Math.Pow(HyAB(HuntLab(0, 1, 0), HuntLab(0, 0, 1)), Qc);

        struct Ctx
        {
            public float4* px;
            public float* y, x, z, l, a, b, l2, a2, b2, edge, point, edge2, point2, res;
            public float3x3 m, mi;
            public float3 white;
            public float cmax;
            public float bg, half;
            public int W;
        }

        static readonly FunctionPointer<BurstOps.Kernel> InF = BurstOps.Compile(InRow), LabF = BurstOps.Compile(LabRow), DiffF = BurstOps.Compile(DiffRow);

        static Ctx NewCtx(int W) => new Ctx
        {
            W = W, cmax = (float)CMax, white = (float3)new double3(White[0], White[1], White[2]),
            m = (float3x3)new double3x3(M[0], M[1], M[2], M[3], M[4], M[5], M[6], M[7], M[8]), mi = (float3x3)new double3x3(Mi[0], Mi[1], Mi[2], Mi[3], Mi[4], Mi[5], Mi[6], Mi[7], Mi[8]),
        };

        static readonly Dictionary<(ulong, float, int), Prepared> s_prepared = new Dictionary<(ulong, float, int), Prepared>();
        static long s_preparedPixels;
        const long MaxPreparedPixels = 8L << 20;

        /// <summary>元の絵の下ごしらえ: 1 回のビルドの中で、目安・圧縮した結果・パレットの形式ごとに同じ絵と比べるので、覚えておく。</summary>
        static Prepared PreparedOf(float[] px, float bg, int W, int H)
        {
            var key = (BuildCache.Hash(px), bg, W);
            lock (s_prepared)
                if (s_prepared.TryGetValue(key, out var hit)) return hit;
            var p = new Prepared(px, bg, W, H);
            lock (s_prepared)
            {
                if (s_preparedPixels + px.Length / 4 > MaxPreparedPixels) return p;
                if (s_prepared.ContainsKey(key)) return p;
                s_prepared[key] = p;
                s_preparedPixels += px.Length / 4;
            }

            return p;
        }

        internal static void ClearCache()
        {
            lock (s_prepared)
            {
                s_prepared.Clear();
                s_preparedPixels = 0;
            }
        }

        /// <summary>画素ごとの FLIP (乗算済み RGBA の 2 枚を黒・白の背景に合成したものの平均)。</summary>
        public static float[] Map(float[] o, float[] d, int W, int H)
        {
            var res = new float[W * H];
            // どちらも全部不透明なら、背景によらない
            bool opaque = true;
            for (int i = 3; i < o.Length && opaque; i += 4) opaque = o[i] >= 1f && d[i] >= 1f;
            foreach (float bg in opaque ? new[] { 0f } : new[] { 0f, 1f })
            {
                var a = PreparedOf(o, bg, W, H);
                var b = new Prepared(d, bg, W, H);
                var c = NewCtx(W);
                c.half = opaque ? 1f : 0.5f;
                fixed (float* l = a.lab[0], x = a.lab[1], y = a.lab[2], l2 = b.lab[0], x2 = b.lab[1], y2 = b.lab[2], e = a.edge, e2 = b.edge, p = a.point, p2 = b.point, r = res)
                {
                    c.l = l;
                    c.a = x;
                    c.b = y;
                    c.l2 = l2;
                    c.a2 = x2;
                    c.b2 = y2;
                    c.edge = e;
                    c.edge2 = e2;
                    c.point = p;
                    c.point2 = p2;
                    c.res = r;
                    BurstOps.Run(DiffF, ref c, H);
                }

                b.Free();
            }

            return res;
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void DiffRow(void* ctx, int y)
        {
            ref var c = ref *(Ctx*)ctx;
            float pc = Pc * c.cmax;
            for (int i = y * c.W; i < (y + 1) * c.W; i++)
            {
                float da = c.a[i] - c.a2[i], db = c.b[i] - c.b2[i];
                float de = math.pow(math.abs(c.l[i] - c.l2[i]) + math.sqrt(da * da + db * db), Qc);
                float dc = de < pc ? Pt / pc * de : math.min(1, Pt + (de - pc) / (c.cmax - pc) * (1 - Pt));
                float df = math.max(math.abs(c.edge[i] - c.edge2[i]), math.abs(c.point[i] - c.point2[i]));
                df = math.sqrt(math.min(1, df / 1.4142135623730951f));
                c.res[i] += math.pow(dc, 1 - df) * c.half;
            }
        }

        static double Sq(double v) => v * v;

        /// <summary>1 枚分の下ごしらえ: 目の解像度でぼかした色 (Hunt 補正した L*a*b*) と、輪郭・点の強さ。</summary>
        sealed class Prepared
        {
            public readonly float[][] lab = new float[3][];
            public readonly float[] edge, point;

            public void Free() => BurstOps.Return(lab[0], lab[1], lab[2], edge, point);

            public Prepared(float[] px, float bg, int W, int H)
            {
                int n = W * H;
                float[] Y = BurstOps.Rent(n), Cx = BurstOps.Rent(n), Cz = BurstOps.Rent(n);
                var ctx = NewCtx(W);
                ctx.bg = bg;
                fixed (float* p = px, y = Y, x = Cx, z = Cz)
                {
                    ctx.px = (float4*)p;
                    ctx.y = y;
                    ctx.x = x;
                    ctx.z = z;
                    BurstOps.Run(InF, ref ctx, H);
                }

                // 輪郭 (1 次微分)・点 (2 次微分) の強さ
                double sd = 0.5 * 0.082 * Ppd;
                int rf = (int)Math.Ceiling(3 * sd);
                float[] g0 = new float[rf * 2 + 1], g1 = new float[rf * 2 + 1], g2 = new float[rf * 2 + 1];
                double s0 = 0, p1 = 0, p2 = 0, n2 = 0;
                for (int t = -rf; t <= rf; t++)
                {
                    double e = Math.Exp(-t * t / (2 * sd * sd)), v2 = (t * t / (sd * sd) - 1) * e;
                    s0 += e;
                    if (t < 0) p1 += -t * e;
                    if (v2 > 0) p2 += v2;
                    else n2 -= v2;
                }

                for (int t = -rf; t <= rf; t++)
                {
                    double e = Math.Exp(-t * t / (2 * sd * sd)), v2 = (t * t / (sd * sd) - 1) * e;
                    g0[t + rf] = (float)(e / s0);
                    g1[t + rf] = (float)(-t * e / p1);
                    g2[t + rf] = (float)(v2 > 0 ? v2 / p2 : v2 / n2);
                }

                var yn = BurstOps.Rent(n);
                Combine(yn, Y, null, 1 / 116f, 16 / 116f, W, H);
                edge = Magnitude(yn, W, H, g0, g1);
                point = Magnitude(yn, W, H, g0, g2);
                BurstOps.Return(yn);

                // 目の解像度 (コントラスト感度) でぼかす。明るさ・赤緑・黄青で幅が違う
                var fy = Csf(Y, W, H, (1, 0.0047));
                var fx = Csf(Cx, W, H, (1, 0.0053));
                var fz = Csf(Cz, W, H, (34.1, 0.04), (13.5, 0.025));
                for (int c = 0; c < 3; c++) lab[c] = BurstOps.Rent(n);
                fixed (float* y = fy, x = fx, z = fz, l = lab[0], a = lab[1], b = lab[2])
                {
                    ctx.y = y;
                    ctx.x = x;
                    ctx.z = z;
                    ctx.l = l;
                    ctx.a = a;
                    ctx.b = b;
                    BurstOps.Run(LabF, ref ctx, H);
                }

                BurstOps.Return(Y, Cx, Cz, fy, fx, fz);
            }
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void InRow(void* ctx, int y)
        {
            ref var c = ref *(Ctx*)ctx;
            for (int i = y * c.W; i < (y + 1) * c.W; i++)
            {
                float3 v = c.px[i].xyz + c.bg * (1 - c.px[i].w);
                v = math.select(math.pow((math.min(1, v) + 0.055f) / 1.055f, 2.4f), v / 12.92f, v <= 0.04045f);
                v = math.mul(c.m, v) / c.white;
                c.y[i] = (float)(116 * v.y - 16);
                c.x[i] = (float)(500 * (v.x - v.y));
                c.z[i] = (float)(200 * (v.y - v.z));
            }
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void LabRow(void* ctx, int y)
        {
            ref var c = ref *(Ctx*)ctx;
            for (int i = y * c.W; i < (y + 1) * c.W; i++)
            {
                float yy = (c.y[i] + 16) / 116.0f;
                var v = new float3(c.x[i] / 500.0f + yy, yy, yy - c.z[i] / 200.0f) * c.white;
                // 線形 sRGB に戻して 0〜1 に収め、L*a*b* (Hunt 補正) にする
                v = math.mul(c.m, math.saturate(math.mul(c.mi, v))) / c.white;
                v = math.select(v * (841.0f / 108) + 4.0f / 29, math.pow(math.max(v, 1e-12f), 1.0f / 3), v > 216.0f / 24389);
                float L = 116 * v.y - 16;
                c.l[i] = (float)L;
                c.a[i] = (float)(0.01f * L * 500 * (v.x - v.y));
                c.b[i] = (float)(0.01f * L * 200 * (v.y - v.z));
            }
        }

        static double HyAB((double l, double a, double b) p, (double l, double a, double b) q) =>
            Math.Abs(p.l - q.l) + Math.Sqrt(Sq(p.a - q.a) + Sq(p.b - q.b));

        /// <summary>線形 sRGB → L*a*b*。暗いほど色味の差が見えにくい (Hunt 効果) ので、a・b に明るさを掛ける。</summary>
        static (double l, double a, double b) HuntLab(double r, double g, double b)
        {
            double F(double t) => t > 216.0 / 24389 ? Math.Pow(t, 1.0 / 3) : t * (841.0 / 108) + 4.0 / 29;
            double x = F((M[0] * r + M[1] * g + M[2] * b) / White[0]), y = F((M[3] * r + M[4] * g + M[5] * b) / White[1]), z = F((M[6] * r + M[7] * g + M[8] * b) / White[2]);
            double L = 116 * y - 16;
            return (L, 0.01 * L * 500 * (x - y), 0.01 * L * 200 * (y - z));
        }

        /// <summary>コントラスト感度のぼかし: ガウス (a √(π/b) exp(−π² x² / b)) の和。ガウスごとに横・縦に分けて掛ける。</summary>
        static float[] Csf(float[] v, int W, int H, params (double a, double b)[] gs)
        {
            int r = (int)Math.Ceiling(3 * Math.Sqrt(0.04 / (2 * Math.PI * Math.PI)) * Ppd);
            float[] res = null;
            double total = 0;
            var ks = new (float[] k, double w)[gs.Length];
            for (int gi = 0; gi < gs.Length; gi++)
            {
                var k = new float[r * 2 + 1];
                double s = 0;
                for (int t = -r; t <= r; t++) s += Math.Exp(-Math.PI * Math.PI * Sq(t / Ppd) / gs[gi].b);
                for (int t = -r; t <= r; t++) k[t + r] = (float)(Math.Exp(-Math.PI * Math.PI * Sq(t / Ppd) / gs[gi].b) / s);
                double w = gs[gi].a * Math.Sqrt(Math.PI / gs[gi].b) * s * s;
                ks[gi] = (k, w);
                total += w;
            }

            foreach (var (k, w) in ks)
            {
                var f = BurstOps.Blur(v, W, H, k, k);
                float wt = (float)(w / total);
                if (res == null)
                {
                    if (ks.Length > 1) Combine(f, f, null, wt, 0, W, H);
                    res = f;
                    continue;
                }

                Combine(res, f, res, wt, 0, W, H);
                BurstOps.Return(f);
            }

            return res;
        }

        static float[] Magnitude(float[] v, int W, int H, float[] g0, float[] gd)
        {
            var x = BurstOps.Blur(v, W, H, gd, g0);
            var y = BurstOps.Blur(v, W, H, g0, gd);
            var c = new CombineCtx { W = W, len = 1 };
            fixed (float* px = x, py = y)
            {
                c.d = c.a = px;
                c.b = py;
                BurstOps.Run(CombineF, ref c, H);
            }

            BurstOps.Return(y);
            return x;
        }

        struct CombineCtx
        {
            public float* d, a, b;
            public float mul, add;
            public int W, len;
        }

        static readonly FunctionPointer<BurstOps.Kernel> CombineF = BurstOps.Compile(CombineRow);

        /// <summary>d = a × mul + add (+ b)。</summary>
        static void Combine(float[] d, float[] a, float[] b, float mul, float add, int W, int H)
        {
            fixed (float* pd = d, pa = a, pb = b)
            {
                var c = new CombineCtx { d = pd, a = pa, b = pb, mul = mul, add = add, W = W };
                BurstOps.Run(CombineF, ref c, H);
            }
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void CombineRow(void* ctx, int y)
        {
            ref var c = ref *(CombineCtx*)ctx;
            int i0 = y * c.W, i1 = i0 + c.W;
            if (c.len != 0)
                for (int i = i0; i < i1; i++) c.d[i] = math.sqrt(c.a[i] * c.a[i] + c.b[i] * c.b[i]);
            else if (c.b != null)
                for (int i = i0; i < i1; i++) c.d[i] = c.a[i] * c.mul + c.add + c.b[i];
            else
                for (int i = i0; i < i1; i++) c.d[i] = c.a[i] * c.mul + c.add;
        }

        static double[] Invert(double[] m)
        {
            double a = m[0], b = m[1], c = m[2], d = m[3], e = m[4], f = m[5], g = m[6], h = m[7], i = m[8];
            double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
            return new[]
            {
                (e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det,
                (f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det,
                (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det,
            };
        }
    }
}
