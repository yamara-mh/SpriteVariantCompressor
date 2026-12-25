using AOT;
using Unity.Burst;
using Unity.Mathematics;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>並べ方を決める前の下ごしらえ (比べるための絵・まわりとの差など) の Burst 版。絵は画素ごとに float4 (RGBA または L, a, b, 不透明度)。</summary>
    [BurstCompile(CompileSynchronously = true)]
    internal static unsafe class ViewBurst
    {
        struct Ctx
        {
            public float4* a, b, c, dst;
            public float* f, lut;
            public int w, h, r;
            public float alphaDE, tol;
        }

        static readonly FunctionPointer<BurstOps.Kernel> BoxXf = BurstOps.Compile(BoxX), BoxYf = BurstOps.Compile(BoxY), CmpF = BurstOps.Compile(Cmp), ConF = BurstOps.Compile(Con),
            SmoothXf = BurstOps.Compile(SmoothX), ShrinkF = BurstOps.Compile(Shrink), StepF = BurstOps.Compile(Step);

        /// <summary>縦にまとめて計算する列の数。</summary>
        const int Strip = 64;

        /// <summary>縦横 (2r+1) の平均でぼかす (画像の外は透明 = 0)。このクラスが返す配列は BurstOps.Rent のもの (使い終わったら Return してよい)。</summary>
        internal static float[] BoxBlur(float[] src, int w, int h, int r)
        {
            float[] tmp = BurstOps.Rent(src.Length), res = BurstOps.Rent(src.Length);
            fixed (float* s = src, t = tmp, o = res)
            {
                var c = new Ctx { a = (float4*)s, dst = (float4*)t, w = w, h = h, r = r };
                BurstOps.Run(BoxXf, ref c, h);
                c = new Ctx { a = (float4*)t, dst = (float4*)o, w = w, h = h, r = r };
                BurstOps.Run(BoxYf, ref c, (w + Strip - 1) / Strip);
            }

            BurstOps.Return(tmp);
            return res;
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void BoxX(void* ctx, int y)
        {
            ref var c = ref *(Ctx*)ctx;
            float4* s = c.a + y * c.w, d = c.dst + y * c.w;
            float inv = 1f / (2 * c.r + 1);
            float4 acc = 0;
            for (int x = 0; x <= math.min(c.r, c.w - 1); x++) acc += s[x];
            for (int x = 0; x < c.w; x++)
            {
                d[x] = acc * inv;
                if (x - c.r >= 0) acc -= s[x - c.r];
                if (x + c.r + 1 < c.w) acc += s[x + c.r + 1];
            }
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void BoxY(void* ctx, int strip)
        {
            ref var c = ref *(Ctx*)ctx;
            int x0 = strip * Strip, n = math.min(Strip, c.w - x0), w = c.w;
            float inv = 1f / (2 * c.r + 1);
            var acc = stackalloc float4[Strip];
            for (int x = 0; x < n; x++) acc[x] = 0;
            for (int y = 0; y <= math.min(c.r, c.h - 1); y++)
                for (int x = 0; x < n; x++) acc[x] += c.a[y * w + x0 + x];
            for (int y = 0; y < c.h; y++)
            {
                float4* d = c.dst + y * w + x0;
                for (int x = 0; x < n; x++) d[x] = acc[x] * inv;
                if (y - c.r >= 0)
                {
                    float4* o = c.a + (y - c.r) * w + x0;
                    for (int x = 0; x < n; x++) acc[x] -= o[x];
                }

                if (y + c.r + 1 < c.h)
                {
                    float4* i = c.a + (y + c.r + 1) * w + x0;
                    for (int x = 0; x < n; x++) acc[x] += i[x];
                }
            }
        }

        /// <summary>
        /// 乗算しない色にする。完全に透明な画素の RGB は、まわりの不透明な色を混ぜたもの (5x5、なければ 9x9 の不透明度で重みを付けた平均。
        /// それもなければ黒) で埋める。
        /// </summary>
        internal static float[] Straight(float[] src, int w, int h)
        {
            float[] n2 = BoxBlur(src, w, h, 2), n4 = BoxBlur(src, w, h, 4), res = BurstOps.Rent(src.Length);
            fixed (float* s = src, p2 = n2, p4 = n4, o = res)
            {
                var c = new Ctx { a = (float4*)s, b = (float4*)p2, c = (float4*)p4, dst = (float4*)o, w = w, h = h };
                BurstOps.Run(CmpF, ref c, h);
            }

            BurstOps.Return(n2, n4);
            return res;
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Cmp(void* ctx, int y)
        {
            ref var c = ref *(Ctx*)ctx;
            for (int q = y * c.w, e = q + c.w; q < e; q++)
            {
                float4 v = c.a[q], f = v.w > 0 ? v : c.b[q].w > 1e-5f ? c.b[q] : c.c[q].w > 1e-5f ? c.c[q] : 0;
                c.dst[q] = new float4(f.w > 0 ? math.min(1f, f.xyz / f.w) : 0, v.w);
            }
        }

        /// <summary>画素ごとの、上下左右のとなりとの差 (DiceLayout.LabDE) の最大。</summary>
        internal static float[] Contrast(float[] lab, int w, int h, float alphaDE)
        {
            var res = BurstOps.Rent(w * h);
            fixed (float* s = lab, o = res)
            {
                var c = new Ctx { a = (float4*)s, f = o, w = w, h = h, alphaDE = alphaDE };
                BurstOps.Run(ConF, ref c, h);
            }

            return res;
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Con(void* ctx, int y)
        {
            ref var c = ref *(Ctx*)ctx;
            int w = c.w;
            for (int x = 0; x < w; x++)
            {
                float4* p = c.a + y * w + x;
                float m = 0;
                if (x > 0) m = math.max(m, DiceBurst.LabDE(p[0], p[-1], c.alphaDE));
                if (x + 1 < w) m = math.max(m, DiceBurst.LabDE(p[0], p[1], c.alphaDE));
                if (y > 0) m = math.max(m, DiceBurst.LabDE(p[0], p[-w], c.alphaDE));
                if (y + 1 < c.h) m = math.max(m, DiceBurst.LabDE(p[0], p[w], c.alphaDE));
                c.f[y * w + x] = m;
            }
        }

        /// <summary>DiceLayout.ShrinkView の 1 色違い分 (limit = この ΔE までの差は、まわりの平均にする)。</summary>
        internal static float[] ShrinkView(float[] pm, int w, int h, float limit, float alphaDE, float[] lut)
        {
            float[] tmp = BurstOps.Rent(pm.Length), res = BurstOps.Rent(pm.Length);
            fixed (float* s = pm, t = tmp, o = res, l = lut)
            {
                var c = new Ctx { a = (float4*)s, dst = (float4*)t, w = w, h = h };
                BurstOps.Run(SmoothXf, ref c, h);
                c = new Ctx { a = (float4*)s, b = (float4*)t, dst = (float4*)o, lut = l, w = w, h = h, tol = limit, alphaDE = alphaDE };
                BurstOps.Run(ShrinkF, ref c, h);
            }

            BurstOps.Return(tmp);
            return res;
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void SmoothX(void* ctx, int y)
        {
            ref var c = ref *(Ctx*)ctx;
            float4* s = c.a + y * c.w, d = c.dst + y * c.w;
            int m = c.w - 1;
            for (int x = 0; x <= m; x++)
                d[x] = s[math.max(0, x - 2)] * (1 / 16f) + s[math.max(0, x - 1)] * (4 / 16f) + s[x] * (6 / 16f) + s[math.min(m, x + 1)] * (4 / 16f) + s[math.min(m, x + 2)] * (1 / 16f);
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Shrink(void* ctx, int y)
        {
            ref var c = ref *(Ctx*)ctx;
            int w = c.w, m = c.h - 1;
            float4* r0 = c.b + math.max(0, y - 2) * w, r1 = c.b + math.max(0, y - 1) * w, r2 = c.b + y * w, r3 = c.b + math.min(m, y + 1) * w, r4 = c.b + math.min(m, y + 2) * w;
            for (int x = 0; x < w; x++)
            {
                float4 f = c.a[y * w + x], o = r0[x] * (1 / 16f) + r1[x] * (4 / 16f) + r2[x] * (6 / 16f) + r3[x] * (4 / 16f) + r4[x] * (1 / 16f);
                c.dst[y * w + x] = DiceBurst.DE(f, o, c.lut, c.alphaDE) > c.tol ? f : o;
            }
        }

        /// <summary>となり (横 = 右、縦 = 上) との差を、これまでの色違いとの大きい方で残す: de = L*a*b* の絵の LabDE (x = 横、y = 縦)、step = 乗算済み RGBA のチャンネルごとの差の最大。</summary>
        internal static void Steps(float[] lab, float[] pm, int w, int h, float alphaDE, float[] res)
        {
            fixed (float* l = lab, p = pm, o = res)
            {
                var c = new Ctx { a = (float4*)l, b = (float4*)p, dst = (float4*)o, w = w, h = h, alphaDE = alphaDE };
                BurstOps.Run(StepF, ref c, h);
            }
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
        static void Step(void* ctx, int y)
        {
            ref var c = ref *(Ctx*)ctx;
            int w = c.w;
            for (int x = 0; x < w; x++)
            {
                int q = y * w + x;
                float4 v = 0;
                if (x + 1 < w)
                {
                    v.x = DiceBurst.LabDE(c.a[q], c.a[q + 1], c.alphaDE);
                    v.z = math.cmax(math.abs(c.b[q] - c.b[q + 1]));
                }

                if (y + 1 < c.h)
                {
                    v.y = DiceBurst.LabDE(c.a[q], c.a[q + w], c.alphaDE);
                    v.w = math.cmax(math.abs(c.b[q] - c.b[q + w]));
                }

                c.dst[q] = math.max(c.dst[q], v);
            }
        }
    }
}
