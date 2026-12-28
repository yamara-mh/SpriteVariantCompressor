using System;
using System.Threading.Tasks;
using AOT;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 時間のかかる画素ごとの計算の Burst 版 (Mono のままの C# の数倍〜数十倍速い)。Job ではなく関数ポインターにしているので、
    /// メインスレッド以外からも、Parallel.For の中からも呼べる。計算は 1 行 (または 1 かたまり) ずつで、行ごとに並列に動かす。
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    internal static unsafe class BurstOps
    {
        /// <summary>ctx = 引数の構造体、i = 行の番号。</summary>
        internal delegate void Kernel(void* ctx, int i);

        internal static FunctionPointer<Kernel> Compile(Kernel f) => BurstCompiler.CompileFunctionPointer(f);

        /// <summary>関数ポインターを作れるのはメインスレッドだけなので、ビルドの始めに全部作っておく。</summary>
        internal static void Warm()
        {
            foreach (var t in new[] { typeof(BurstOps), typeof(Flip), typeof(AstcBurst), typeof(DiceBurst), typeof(DetailFitBurst), typeof(GradientBurst), typeof(ViewBurst), typeof(Upscaler), typeof(Core.SomBurst), typeof(VariantAligner), typeof(MirrorDetector) })
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(t.TypeHandle);
        }

        /// <summary>同時に計算するスレッドの数 (呼び出したスレッドも含む)。</summary>
        internal static readonly int Workers = Math.Max(1, Environment.ProcessorCount);

        /// <summary>1 つも計算が終わらないまま、この秒数がたったら、ほかのスレッドが止まったとみなす (1 行・1 ブロックは長くても 1 秒ほど)。</summary>
        internal static int StallSeconds = 60;

        /// <summary>
        /// 0〜n−1 の行を並列に計算する。Parallel.For を使わないのは、計算中のスレッドがネイティブ側でクラッシュすると永久に待ち続け、
        /// エディターごと操作できなくなるため。ここでは待つのを打ち切って例外にする。
        /// </summary>
        internal static void Run<T>(FunctionPointer<Kernel> f, ref T ctx, int n) where T : unmanaged
        {
            fixed (T* p = &ctx)
            {
                var ip = (IntPtr)p;
                var call = f.Invoke;
                Run(n, i => call((void*)ip, i));
            }
        }

        internal static void Run(int n, Action<int> body)
        {
            if (n <= 0) return;
            int step = Math.Max(1, n / (Workers * 16)), next = 0, done = 0;
            Exception error = null;
            var finished = new System.Threading.ManualResetEventSlim(false);
            void Work()
            {
                while (true)
                {
                    // 番号を取ってから計算する。遅れて始まったスレッドは、残りが無ければ引数に触らずに終わる
                    int from = System.Threading.Interlocked.Add(ref next, step) - step;
                    if (from >= n || from < 0) return;
                    int to = Math.Min(n, from + step);
                    try
                    {
                        for (int i = from; i < to; i++) body(i);
                    }
                    catch (Exception e)
                    {
                        System.Threading.Interlocked.CompareExchange(ref error, e, null);
                    }

                    if (System.Threading.Interlocked.Add(ref done, to - from) >= n) finished.Set();
                }
            }

            for (int t = Math.Min(Workers, (n + step - 1) / step) - 1; t > 0; t--) Task.Run(Work);
            Work();
            // 時刻でなく待った回数で数える (PC のスリープを、止まったと間違えない)
            for (int seen = -1, waits = 0; !finished.Wait(100);)
            {
                int d = System.Threading.Volatile.Read(ref done);
                waits = d == seen ? waits + 1 : 0;
                seen = d;
                if (waits > StallSeconds * 10)
                    throw new WorkerStalledException(SVCLoc.T(
                        "計算中のスレッドが応答しなくなったので、ビルドを中止しました。Unity の内部でクラッシュした可能性があります。シーンを保存してから、エディターを再起動してください (詳しくは Editor.log の \"Crash!!!\")。",
                        "A worker thread stopped responding, so the build was aborted. Something inside Unity may have crashed. Save your scene and restart the editor (see \"Crash!!!\" in Editor.log)."));
            }

            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }

        internal sealed class WorkerStalledException : Exception
        {
            public WorkerStalledException(string message) : base(message) { }
        }

        /// <summary>
        /// 並列の計算で使う作業用のメモリ。スレッドの数だけ最初に 1 回で確保し、使い回す。ブロックごとに大きなメモリを確保しては返すと、
        /// 遅いうえに、Unity のメモリ管理の中でクラッシュすることがあった (0.113.0 まで)。
        /// </summary>
        internal struct Scratch
        {
            public byte* mem;
            public int* busy;
            public int count;
            public long size;

            /// <summary>size = 1 スレッドが使うバイト数、n = 計算の数。</summary>
            public static Scratch Make(long size, int n)
            {
                size = (size + 63) / 64 * 64;
                int count = Math.Max(1, Math.Min(Workers, n)), head = (count * 4 + 63) / 64 * 64;
                var p = (byte*)Unity.Collections.LowLevel.Unsafe.UnsafeUtility.Malloc(head + size * count, 64, Unity.Collections.Allocator.Persistent);
                Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemClear(p, head);
                return new Scratch { busy = (int*)p, mem = p + head, count = count, size = size };
            }

            /// <summary>空いている 1 つを借りる (同時に動く数しか無いので、必ず空きがある)。</summary>
            public byte* Take(out int slot)
            {
                for (slot = 0;; slot = (slot + 1) % count)
                    if (System.Threading.Interlocked.CompareExchange(ref busy[slot], 1, 0) == 0) return mem + slot * size;
            }

            public void Give(int slot) => System.Threading.Interlocked.Exchange(ref busy[slot], 0);

            /// <summary>計算が全部終わってから呼ぶ。止まったスレッドがあるときは、まだ使っているかもしれないので呼ばない (メモリは返さない)。</summary>
            public void Free() => Unity.Collections.LowLevel.Unsafe.UnsafeUtility.Free(busy, Unity.Collections.Allocator.Persistent);
        }

        // ------------------------------------------------------------------ 使い回す配列
        static readonly System.Collections.Generic.Dictionary<int, System.Collections.Generic.Stack<float[]>> s_pool = new System.Collections.Generic.Dictionary<int, System.Collections.Generic.Stack<float[]>>();

        /// <summary>ちょうど長さ n の配列 (中身は前に使ったまま)。画像の大きさの配列を何十枚も作っては捨てるとごみ集めで全体が止まるので、使い回す。</summary>
        internal static float[] Rent(int n)
        {
            lock (s_pool)
                if (s_pool.TryGetValue(n, out var st) && st.Count > 0) return st.Pop();
            return new float[n];
        }

        internal static void Return(params float[][] arrays)
        {
            lock (s_pool)
                foreach (var a in arrays)
                {
                    if (!s_pool.TryGetValue(a.Length, out var st)) s_pool[a.Length] = st = new System.Collections.Generic.Stack<float[]>();
                    if (st.Count < 64) st.Push(a);
                }
        }

        static readonly System.Collections.Generic.Dictionary<int, System.Collections.Generic.Stack<float4[]>> s_pool4 = new System.Collections.Generic.Dictionary<int, System.Collections.Generic.Stack<float4[]>>();

        /// <summary>Rent の float4 版。</summary>
        internal static float4[] Rent4(int n)
        {
            lock (s_pool)
                if (s_pool4.TryGetValue(n, out var st) && st.Count > 0) return st.Pop();
            return new float4[n];
        }

        internal static void Return(float4[] a)
        {
            lock (s_pool)
            {
                if (!s_pool4.TryGetValue(a.Length, out var st)) s_pool4[a.Length] = st = new System.Collections.Generic.Stack<float4[]>();
                if (st.Count < 64) st.Push(a);
            }
        }

        internal static void ClearPool()
        {
            lock (s_pool)
            {
                s_pool.Clear();
                s_pool4.Clear();
            }
        }

        // ------------------------------------------------------------------ 元の絵との差の集計
        struct DiffCtx
        {
            public Color32* o, d;
            public float4* oP, dP;
            public double* row; // 行ごとに Row 個: 背景ごとの 2 乗誤差 3・元の絵の不透明な画素の数・大きな誤差の画素数、区画の列ごとに 2 乗誤差 3・元の絵の不透明な画素の数
            public int W, n, x0, cw;
        }

        const int GN = Quality.Grid.N, RowLen = 5 + GN * 4;
        static readonly FunctionPointer<Kernel> DiffF = Compile(DiffRow);

        /// <summary>
        /// 元の絵 o と描画結果 (dc = ストレートアルファ、または dP = 乗算済み) の誤差を、行ごとに集計する (Quality)。oP・dP に乗算済みの絵も入れる。
        /// 戻り値は行ごとに RowLen 個。x0・cw = 区画に分ける範囲 (横)。
        /// </summary>
        internal static double[] Diff(Color32[] o, Color32[] dc, float4[] dP, float[] oP, float[] dOut, int W, int x0, int cw, out int rowLen)
        {
            int n = o.Length, H = (n + W - 1) / W;
            rowLen = RowLen;
            var rows = new double[H * RowLen];
            fixed (Color32* po = o, pd = dc)
            fixed (float4* pp = dP)
            fixed (float* fo = oP, fd = dOut)
            fixed (double* pr = rows)
            {
                if (pp != null) UnsafeCopy(pp, fd, n);
                var c = new DiffCtx { o = po, d = pd, oP = (float4*)fo, dP = (float4*)fd, row = pr, W = W, n = n, x0 = x0, cw = cw };
                Run(DiffF, ref c, H);
            }

            return rows;
        }

        static void UnsafeCopy(float4* s, float* d, int n) => Buffer.MemoryCopy(s, d, (long)n * 16, (long)n * 16);

        static float4 Premul(Color32 c)
        {
            float a = c.a / 255f;
            return new float4(new float3(c.r, c.g, c.b) / 255f * a, a);
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(Kernel))]
        static void DiffRow(void* ctx, int y)
        {
            ref var c = ref *(DiffCtx*)ctx;
            double* r = c.row + y * RowLen;
            for (int i = y * c.W, e = math.min(c.n, i + c.W), x = 0; i < e; i++, x++)
            {
                float4 o = Premul(c.o[i]);
                if (c.d != null) c.dP[i] = Premul(c.d[i]);
                float4 d = c.dP[i];
                c.oP[i] = o;
                if (o.w <= 0 && d.w <= 0) continue;
                // 黒・灰・白の背景
                float3 v0 = o.xyz - d.xyz, v2 = v0 + (d.w - o.w), v1 = v0 + (d.w - o.w) * 0.5f;
                var se = new float3(math.lengthsq(v0), math.lengthsq(v1), math.lengthsq(v2)) / 3f;
                r[0] += se.x;
                r[1] += se.y;
                r[2] += se.z;
                // 誤差は元の絵の外 (描いた絵だけが不透明な画素) も足すが、画素の数は元の絵の分だけ数える (Quality の説明)
                int own = o.w > 0 ? 1 : 0;
                r[3] += own;
                if (math.cmax(se) > 0.25f * 0.25f) r[4]++;
                int cx = x - c.x0;
                if (cx < 0 || cx >= c.cw) continue;
                double* q = r + 5 + cx * GN / c.cw * 4;
                q[0] += se.x;
                q[1] += se.y;
                q[2] += se.z;
                q[3] += own;
            }
        }

        // ------------------------------------------------------------------ 縦横に分けたぼかし
        struct BlurCtx
        {
            public float* src, dst, k;
            public int W, H, r;
        }

        static readonly FunctionPointer<Kernel> BlurXf = Compile(BlurX), BlurYf = Compile(BlurY);

        /// <summary>1 チャンネルの絵を、横 kx・縦 ky で畳み込む (端は伸ばす)。</summary>
        internal static float[] Blur(float[] f, int W, int H, float[] kx, float[] ky)
        {
            float[] t = Rent(W * H), o = Rent(W * H);
            fixed (float* pf = f, pt = t, po = o, px = kx, py = ky)
            {
                var c = new BlurCtx { src = pf, dst = pt, k = px, W = W, H = H, r = kx.Length / 2 };
                Run(BlurXf, ref c, H);
                c = new BlurCtx { src = pt, dst = po, k = py, W = W, H = H, r = ky.Length / 2 };
                Run(BlurYf, ref c, H);
            }

            Return(t);
            return o;
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(Kernel))]
        static void BlurX(void* ctx, int y)
        {
            ref var c = ref *(BlurCtx*)ctx;
            int W = c.W, r = c.r;
            float* s = c.src + y * W, d = c.dst + y * W;
            for (int x = 0; x < W; x++) d[x] = 0;
            for (int t = -r; t <= r; t++)
            {
                float k = c.k[t + r];
                int a = math.clamp(-t, 0, W), b = math.clamp(W - t, 0, W);
                for (int x = 0; x < a; x++) d[x] += s[0] * k;
                for (int x = a; x < b; x++) d[x] += s[x + t] * k;
                for (int x = b; x < W; x++) d[x] += s[W - 1] * k;
            }
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(Kernel))]
        static void BlurY(void* ctx, int y)
        {
            ref var c = ref *(BlurCtx*)ctx;
            float* d = c.dst + y * c.W;
            for (int x = 0; x < c.W; x++) d[x] = 0;
            for (int t = -c.r; t <= c.r; t++)
            {
                float* s = c.src + math.clamp(y + t, 0, c.H - 1) * c.W;
                float k = c.k[t + c.r];
                for (int x = 0; x < c.W; x++) d[x] += s[x] * k;
            }
        }

        // ------------------------------------------------------------------ L*a*b*
        struct LabCtx
        {
            public Color32* px;
            public float* f, dst, lut;
            public int n;
            public bool embed;
        }

        const int Chunk = 4096;
        static readonly FunctionPointer<Kernel> LabF = Compile(LabRow), LabPremulF = Compile(LabPremulRow);
        static readonly float[] s_lin = BuildLin();

        static float[] BuildLin()
        {
            var t = new float[256];
            for (int i = 0; i < 256; i++)
            {
                double c = i / 255.0;
                t[i] = (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4));
            }

            return t;
        }

        /// <summary>色 (不透明度は見ない) → L*a*b* (画素ごとに 3 つ)。DiceLayout.ToLab と同じ。</summary>
        internal static float[] Lab(Color32[] px)
        {
            var d = new float[px.Length * 3];
            fixed (Color32* p = px)
            fixed (float* o = d, l = s_lin)
            {
                var c = new LabCtx { px = p, dst = o, lut = l, n = px.Length };
                Run(LabF, ref c, (px.Length + Chunk - 1) / Chunk);
            }

            return d;
        }

        /// <summary>乗算済み RGBA の絵 → (L, a, b, 不透明度) (透明な画素は L = a = b = 0)。embed なら、差の長さがそのまま ΔE になるように (L, a, b) × 不透明度、不透明度 × 100。lut = 0〜1 を 4096 に分けた sRGB → 線形の表。</summary>
        internal static float[] LabPremul(float[] f, float[] lut, bool embed = false)
        {
            var d = Rent(f.Length);
            fixed (float* p = f, o = d, l = lut)
            {
                var c = new LabCtx { f = p, dst = o, lut = l, n = f.Length / 4, embed = embed };
                Run(LabPremulF, ref c, (c.n + Chunk - 1) / Chunk);
            }

            return d;
        }

        static float3 ToLab(float3 lin)
        {
            float3 t = new float3(math.dot(lin, new float3(0.4124f, 0.3576f, 0.1805f)) / 0.95047f, math.dot(lin, new float3(0.2126f, 0.7152f, 0.0722f)),
                math.dot(lin, new float3(0.0193f, 0.1192f, 0.9505f)) / 1.08883f);
            float3 v = math.select((24389f / 27f * t + 16f) / 116f, math.pow(math.max(t, 1e-9f), 1f / 3f), t > 216f / 24389f);
            return new float3(116 * v.y - 16, 500 * (v.x - v.y), 200 * (v.y - v.z));
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(Kernel))]
        static void LabRow(void* ctx, int j)
        {
            ref var c = ref *(LabCtx*)ctx;
            int to = math.min(c.n, (j + 1) * Chunk);
            for (int i = j * Chunk; i < to; i++)
            {
                var p = c.px[i];
                float3 v = ToLab(new float3(c.lut[p.r], c.lut[p.g], c.lut[p.b]));
                c.dst[i * 3] = v.x;
                c.dst[i * 3 + 1] = v.y;
                c.dst[i * 3 + 2] = v.z;
            }
        }

        static float Lin(float* lut, float v)
        {
            if (v <= 0) return 0;
            if (v >= 1) return 1;
            float x = v * 4096f;
            int i = (int)x;
            return lut[i] + (lut[i + 1] - lut[i]) * (x - i);
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(Kernel))]
        static void LabPremulRow(void* ctx, int j)
        {
            ref var c = ref *(LabCtx*)ctx;
            int to = math.min(c.n, (j + 1) * Chunk);
            for (int i = j * Chunk; i < to; i++)
            {
                float4 p = ((float4*)c.f)[i];
                float3 v = 0;
                if (p.w > 1e-4f) v = ToLab(new float3(Lin(c.lut, p.x / p.w), Lin(c.lut, p.y / p.w), Lin(c.lut, p.z / p.w)));
                ((float4*)c.dst)[i] = c.embed ? new float4(v * p.w, p.w * 100f) : new float4(v, p.w);
            }
        }

        // ------------------------------------------------------------------ 画像の最適加工: 似た色どうしの平均 (OptimizeImages)
        struct BilateralCtx
        {
            public float4* f, g, lab; // 画素 × 色違い (lab = 差の長さが ΔE になる値)
            public bool* keep;
            public int w, h, K;
            public float sigma;
            public bool flatten;
        }

        static readonly FunctionPointer<Kernel> BilateralF = Compile(BilateralRow);

        /// <summary>f = 画素 × 色違いの乗算済み RGBA。sigma = 混ぜる色の差 (ΔE)。keep (null 可) の画素は変えない。flatten = 近い画素の単純な平均 (まわり全部が近いときだけ)。</summary>
        internal static float4[] Bilateral(float4[] f, bool[] keep, int w, int h, int K, float sigma, bool flatten, float[] lut)
        {
            var g = Rent4(f.Length);
            Array.Copy(f, g, f.Length);
            var lab = Rent4(f.Length);
            fixed (float4* pf = f, pg = g, pl = lab)
            fixed (float* lt = lut)
            fixed (bool* pk = keep)
            {
                var lc = new LabCtx { f = (float*)pf, dst = (float*)pl, lut = lt, n = w * h * K, embed = true };
                Run(LabPremulF, ref lc, (lc.n + Chunk - 1) / Chunk);
                var c = new BilateralCtx { f = pf, g = pg, lab = pl, keep = pk, w = w, h = h, K = K, sigma = sigma, flatten = flatten };
                Run(BilateralF, ref c, h);
            }

            Return(lab);
            return g;
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(Kernel))]
        static void BilateralRow(void* ctx, int y)
        {
            ref var c = ref *(BilateralCtx*)ctx;
            int w = c.w, h = c.h, K = c.K;
            float sigma = c.sigma;
            var wt = stackalloc float[9];
            var nb = stackalloc int[9];
            for (int x = 0; x < w; x++)
            {
                int p = y * w + x;
                float4* fp = c.f + p * K;
                bool any = false;
                for (int k = 0; k < K && !any; k++) any = fp[k].w > 0;
                if (!any || c.keep != null && c.keep[p]) continue;
                int m = 0;
                bool allNear = true;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int qx = x + dx, qy = y + dy;
                        if (qx < 0 || qy < 0 || qx >= w || qy >= h) continue;
                        int q = qy * w + qx;
                        float d2 = 0;
                        for (int k = 0; k < K; k++) d2 = math.max(d2, math.lengthsq(c.lab[p * K + k] - c.lab[q * K + k]));
                        float d = math.sqrt(d2), v = 1;
                        if (c.flatten)
                        {
                            if (d > sigma * 0.5f) allNear = false;
                            if (d > sigma) continue;
                        }
                        else
                        {
                            v = math.exp(-(d / sigma) * (d / sigma));
                            if (v < 1e-3f) continue;
                        }

                        wt[m] = v;
                        nb[m++] = q;
                    }

                if (c.flatten && !allNear || m == 0) continue;
                for (int k = 0; k < K; k++)
                {
                    float a = fp[k].w;
                    if (a <= 0) continue;
                    float4 s = 0;
                    for (int i = 0; i < m; i++) s += wt[i] * c.f[nb[i] * K + k];
                    if (s.w <= 0) continue;
                    // 近い画素の (乗算済みの) 平均を、この画素の不透明度に合わせる
                    c.g[p * K + k] = new float4(s.xyz / s.w * a, a);
                }
            }
        }

        // ------------------------------------------------------------------ 画像の最適加工: 平面のあてはめ (SmoothFlatNoise・FlattenFlatAreas)
        struct PlaneCtx
        {
            public Color32* px;
            public float* lab;
            public bool* ok;
            public int w, h;
            public float thr2, edge2, slope2;
        }

        static readonly FunctionPointer<Kernel> PlaneF = Compile(PlaneRow);

        /// <summary>
        /// ok のうち、まわり 3 × 3 に不透明でない画素がある所と、色 (L*a*b*) が平面からずれる所・傾いた所を false にする。
        /// thr2 = 中心のずれ、edge2 = まわりのずれ、slope2 = 傾きの、それぞれ 2 乗の上限。
        /// </summary>
        internal static void PlaneFit(Color32[] px, float[] lab, bool[] ok, int w, int h, float thr2, float edge2, float slope2)
        {
            fixed (Color32* p = px)
            fixed (float* l = lab)
            fixed (bool* o = ok)
            {
                var c = new PlaneCtx { px = p, lab = l, ok = o, w = w, h = h, thr2 = thr2, edge2 = edge2, slope2 = slope2 };
                Run(PlaneF, ref c, h);
            }
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(Kernel))]
        static void PlaneRow(void* ctx, int y)
        {
            ref var c = ref *(PlaneCtx*)ctx;
            int w = c.w;
            var v = stackalloc float3[9];
            for (int x = 0; x < w; x++)
            {
                int q = y * w + x;
                if (!c.ok[q]) continue;
                c.ok[q] = false;
                if (x < 1 || y < 1 || x >= w - 1 || y >= c.h - 1) continue;
                bool good = true;
                float3 mean = 0, gx = 0, gy = 0;
                for (int i = 0; i < 9; i++)
                {
                    int dx = i % 3 - 1, dy = i / 3 - 1, o = q + dy * w + dx;
                    good &= c.px[o].a >= 250;
                    v[i] = new float3(c.lab[o * 3], c.lab[o * 3 + 1], c.lab[o * 3 + 2]);
                    mean += v[i] / 9f;
                    gx += v[i] * dx / 6f;
                    gy += v[i] * dy / 6f;
                }

                if (!good || math.dot(gx, gx) + math.dot(gy, gy) >= c.slope2) continue;
                for (int i = 0; i < 9 && good; i++)
                {
                    float3 r = v[i] - (mean + gx * (i % 3 - 1) + gy * (i / 3 - 1));
                    float e = math.dot(r, r);
                    good = i == 4 ? e < c.thr2 : e <= c.edge2;
                }

                c.ok[q] = good;
            }
        }

        // ------------------------------------------------------------------ 画像の最適加工: まわりのどれとも違う画素 (RemoveStrayPixels)
        struct AloneCtx
        {
            public float* lab;
            public bool* opaque, res;
            public int w, h;
            public float t2;
        }

        static readonly FunctionPointer<Kernel> AloneF = Compile(AloneRow);

        /// <summary>まわり 3 × 3 が全部 opaque で、となりの 8 画素のどれとも色の差の 2 乗が t2 を超える画素。</summary>
        internal static bool[] Alone(float[] lab, bool[] opaque, int w, int h, float t2)
        {
            var res = new bool[w * h];
            fixed (float* l = lab)
            fixed (bool* o = opaque, r = res)
            {
                var c = new AloneCtx { lab = l, opaque = o, res = r, w = w, h = h, t2 = t2 };
                Run(AloneF, ref c, h);
            }

            return res;
        }

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(Kernel))]
        static void AloneRow(void* ctx, int y)
        {
            ref var c = ref *(AloneCtx*)ctx;
            if (y < 1 || y >= c.h - 1) return;
            for (int x = 1; x < c.w - 1; x++)
            {
                int q = y * c.w + x;
                bool ok = c.opaque[q];
                for (int i = 0; i < 9 && ok; i++)
                {
                    int o = q + (i / 3 - 1) * c.w + i % 3 - 1;
                    if (o == q) continue;
                    float a = c.lab[q * 3] - c.lab[o * 3], b = c.lab[q * 3 + 1] - c.lab[o * 3 + 1], d = c.lab[q * 3 + 2] - c.lab[o * 3 + 2];
                    ok = c.opaque[o] && a * a + b * b + d * d > c.t2;
                }

                c.res[q] = ok;
            }
        }

        // ------------------------------------------------------------------ 描画結果の画素 (Quality.SampleAt と同じ計算)
        struct ReconCtx
        {
            public Color32* index, palette;
            public float4* tex, res;
            public float* pos;
            public int iw, ih, G, row, n, W;
            public float maxScale;
            public bool* bil;
            public bool snap, point, easu;
        }

        static readonly FunctionPointer<Kernel> TexelF = Compile(TexelRow), SampleF = Compile(SampleRow);

        /// <summary>
        /// 段 variant の絵 (乗算済み RGBA。pos の画素の並び)。先にインデックス画像の全部のテクセルを色にしておき、画素ごとにはそれを補間するだけにする。
        /// </summary>
        internal static float4[] Recon(Quality.ReconSource s, float[] pos, int W, int variant)
        {
            int n = pos.Length / 2;
            float4[] tex = Rent4(s.width * s.height), res = Rent4(n);
            fixed (Color32* pi = s.index, pp = s.palette)
            fixed (float4* pt = tex, pr = res)
            fixed (float* po = pos)
            fixed (bool* pb = s.Bilinear(variant))
            {
                var c = new ReconCtx
                {
                    bil = pb, index = pi, palette = pp, tex = pt, res = pr, pos = po, iw = s.width, ih = s.height, G = s.G, row = variant * s.G, n = n, W = W,
                    maxScale = s.easuMaxScale, snap = s.snap, point = s.point, easu = s.easu,
                };
                Run(TexelF, ref c, s.height);
                Run(SampleF, ref c, (n + W - 1) / W);
            }

            Return(tex);
            return res;
        }

        /// <summary>段 variant の、インデックスの全部のテクセルの色 (乗算済み)。</summary>
        internal static float4[] Texels(Quality.ReconSource s, int variant)
        {
            var tex = Rent4(s.width * s.height);
            fixed (Color32* pi = s.index, pp = s.palette)
            fixed (float4* pt = tex)
            {
                var c = new ReconCtx { index = pi, palette = pp, tex = pt, iw = s.width, ih = s.height, G = s.G, row = variant * s.G, snap = s.snap };
                Run(TexelF, ref c, s.height);
            }

            return tex;
        }

        static float4 ClampPremul(float4 c)
        {
            float a = math.saturate(c.w);
            return a < 0.75f / 255f ? 0 : new float4(math.clamp(c.xyz, 0, a), a);
        }

        static float4 F4(Color32 c) => new float4(c.r, c.g, c.b, c.a);

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(Kernel))]
        static void TexelRow(void* ctx, int y)
        {
            ref var c = ref *(ReconCtx*)ctx;
            int G = c.G;
            for (int i = y * c.iw; i < (y + 1) * c.iw; i++)
            {
                var p = c.index[i];
                if (c.palette == null)
                {
                    float4 v = F4(p) / 255f;
                    c.tex[i] = v.w < 0.75f / 255f ? 0 : new float4(v.xyz * v.w, v.w);
                    continue;
                }

                float u = p.r * (G - 1) / 255f, w = p.a * (G - 1) / 255f;
                if (c.snap)
                {
                    u = math.floor(u + 0.5f);
                    w = math.floor(w + 0.5f);
                }

                int x0 = math.min((int)u, G - 2), y0 = math.min((int)w, G - 2);
                float fx = u - x0, fy = w - y0;
                Color32* q = c.palette + (c.row + y0) * G + x0;
                c.tex[i] = ClampPremul((F4(q[0]) * ((1 - fx) * (1 - fy)) + F4(q[1]) * (fx * (1 - fy)) + F4(q[G]) * ((1 - fx) * fy) + F4(q[G + 1]) * (fx * fy)) / 255f);
            }
        }

        static float Step(ref ReconCtx c, int i, int j, int axis)
        {
            if (j < 0 || j >= c.n || c.pos[j * 2] < 0) return float.NaN;
            float d = math.abs(c.pos[j * 2 + axis] - c.pos[i * 2 + axis]) + math.abs(c.pos[j * 2 + 1 - axis] - c.pos[i * 2 + 1 - axis]);
            return d < 2f ? d : float.NaN;
        }

        /// <summary>画素 i のまわりで、テクセルが画素より大きいか (シェーダーの fwidth(p) &lt; 1)。となりの画素 (同じ区間の中) との位置の差から求める。</summary>
        static bool Magnified(ref ReconCtx c, int i)
        {
            int x = i % c.W;
            float sx = x + 1 < c.W ? Step(ref c, i, i + 1, 0) : float.NaN;
            if (math.isnan(sx) && x > 0) sx = Step(ref c, i, i - 1, 0);
            float sy = Step(ref c, i, i + c.W, 1);
            if (math.isnan(sy)) sy = Step(ref c, i, i - c.W, 1);
            if (math.isnan(sx) && math.isnan(sy)) return false;
            return math.max(math.isnan(sx) ? 0 : sx, math.isnan(sy) ? 0 : sy) <= c.maxScale + 0.001f;
        }

        static float4 Tex(ref ReconCtx c, int x, int y) => c.tex[math.clamp(y, 0, c.ih - 1) * c.iw + math.clamp(x, 0, c.iw - 1)];

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(Kernel))]
        static void SampleRow(void* ctx, int y)
        {
            ref var c = ref *(ReconCtx*)ctx;
            int to = math.min(c.n, (y + 1) * c.W);
            for (int i = y * c.W; i < to; i++)
            {
                float px = c.pos[i * 2], py = c.pos[i * 2 + 1];
                if (px < 0)
                {
                    c.res[i] = 0; // 使い回しの配列なので、描かない所も書く
                    continue;
                }

                if (c.point)
                {
                    c.res[i] = Tex(ref c, (int)math.floor(px), (int)math.floor(py));
                    continue;
                }

                float u = px - 0.5f, v = py - 0.5f;
                int x0 = (int)math.floor(u), y0 = (int)math.floor(v);
                float fx = u - x0, fy = v - y0;
                if (fx < 1e-4f && fy < 1e-4f) c.res[i] = Tex(ref c, x0, y0);
                else if (c.easu && (c.bil == null || !c.bil[i]) && Magnified(ref c, i)) c.res[i] = ClampPremul(EasuBurst.At(c.tex, c.iw, c.ih, x0, y0, fx, fy));
                else
                    c.res[i] = ClampPremul(Tex(ref c, x0, y0) * ((1 - fx) * (1 - fy)) + Tex(ref c, x0 + 1, y0) * (fx * (1 - fy)) +
                                           Tex(ref c, x0, y0 + 1) * ((1 - fx) * fy) + Tex(ref c, x0 + 1, y0 + 1) * (fx * fy));
            }
        }

        // ------------------------------------------------------------------ FSR 1 とバイリニアの比べ (FilterChoice)
        /// <summary>1 区間を scale 倍で描いて比べる範囲。画素 (x, y) の中心のテクセルの位置 = p0 + x·sx + y·sy。</summary>
        internal struct FilterJob
        {
            public int region, scale, x0, y0, x1, y1;
            public Vector2 p0, sx, sy;
            public double easu, bilinear;
        }

        struct FilterCtx
        {
            public float4* tex, hi;
            public FilterJob* jobs;
            public Color32* up; // 2 倍に拡大した元画像 (null = バイキュービックで拡大する)
            public int iw, ih, W, H;
            public float grad;
        }

        static readonly FunctionPointer<Kernel> FilterF = Compile(FilterRow);

        /// <summary>区間ごとに EASU・バイリニアで描いた結果と元画像 (hi。乗算済み) の差の 2 乗の和を求める (jobs の easu・bilinear に入れる)。</summary>
        internal static void CompareFilters(float4[] tex, int iw, int ih, float[] hi, int W, int H, FilterJob[] jobs, float grad, Color32[] up = null)
        {
            if (jobs.Length == 0) return;
            fixed (float4* t = tex)
            fixed (float* h = hi)
            fixed (FilterJob* j = jobs)
            fixed (Color32* u = up)
            {
                var c = new FilterCtx { tex = t, hi = (float4*)h, jobs = j, iw = iw, ih = ih, W = W, H = H, grad = grad, up = u };
                Run(FilterF, ref c, jobs.Length);
            }
        }

        static float4 CubicW(float f) => new float4(
            f * (-0.5f + f * (1 - 0.5f * f)), 1 + f * f * (1.5f * f - 2.5f), f * (0.5f + f * (2 - 1.5f * f)), f * f * (0.5f * f - 0.5f));

        [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(Kernel))]
        static void FilterRow(void* ctx, int index)
        {
            ref var c = ref *(FilterCtx*)ctx;
            ref var j = ref c.jobs[index];
            int n = j.x1 - j.x0, xm = c.W - 1, ym = c.H - 1;
            // 1 つ下の行の誤差 (となりの画素との差のずれを見るため)
            float4* pe = stackalloc float4[n], pb = stackalloc float4[n];
            double se = 0, sb = 0;
            for (int y = j.y0; y < j.y1; y++)
            {
                float4 le = 0, lb = 0;
                for (int x = j.x0; x < j.x1; x++)
                {
                    float4 want;
                    if (j.scale == 1) want = c.hi[y * c.W + x];
                    else if (j.scale == 2 && c.up != null)
                    {
                        var u = c.up[y * 2 * c.W + x];
                        want = new float4(u.r, u.g, u.b, u.a) / 255f;
                    }
                    else
                    {
                        float hx = (x + 0.5f) / j.scale - 0.5f, hy = (y + 0.5f) / j.scale - 0.5f;
                        int bx = (int)math.floor(hx), by = (int)math.floor(hy);
                        float4 wx = CubicW(hx - bx), wy = CubicW(hy - by);
                        want = 0;
                        for (int v = 0; v < 4; v++)
                        {
                            float4* row = c.hi + math.clamp(by + v - 1, 0, ym) * c.W;
                            want += wy[v] * (row[math.clamp(bx - 1, 0, xm)] * wx.x + row[math.clamp(bx, 0, xm)] * wx.y + row[math.clamp(bx + 1, 0, xm)] * wx.z + row[math.clamp(bx + 2, 0, xm)] * wx.w);
                        }

                        want = math.saturate(want);
                    }

                    float2 p = new float2(j.p0.x + x * j.sx.x + y * j.sy.x, j.p0.y + x * j.sx.y + y * j.sy.y) - 0.5f;
                    int x0 = (int)math.floor(p.x), y0 = (int)math.floor(p.y);
                    float fx = p.x - x0, fy = p.y - y0;
                    int xa = math.clamp(x0, 0, c.iw - 1), xb = math.clamp(x0 + 1, 0, c.iw - 1);
                    float4* ra = c.tex + math.clamp(y0, 0, c.ih - 1) * c.iw, rb = c.tex + math.clamp(y0 + 1, 0, c.ih - 1) * c.iw;
                    float4 b = math.lerp(math.lerp(ra[xa], ra[xb], fx), math.lerp(rb[xa], rb[xb], fx), fy) - want;
                    float4 e = EasuBurst.At(c.tex, c.iw, c.ih, x0, y0, fx, fy) - want;
                    se += math.dot(e, e);
                    sb += math.dot(b, b);
                    int i = x - j.x0;
                    if (i > 0)
                    {
                        se += c.grad * math.dot(e - le, e - le);
                        sb += c.grad * math.dot(b - lb, b - lb);
                    }

                    if (y > j.y0)
                    {
                        se += c.grad * math.dot(e - pe[i], e - pe[i]);
                        sb += c.grad * math.dot(b - pb[i], b - pb[i]);
                    }

                    pe[i] = le = e;
                    pb[i] = lb = b;
                }
            }

            j.easu = se;
            j.bilinear = sb;
        }
    }
}
