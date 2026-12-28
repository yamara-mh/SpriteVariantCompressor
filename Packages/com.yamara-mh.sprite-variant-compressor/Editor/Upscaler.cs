using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AOT;
using Unity.Burst;
using Unity.Burst.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 元画像を waifu2x (upconv_7、アニメ・イラスト用、ノイズ除去なし) で 2 倍に拡大した絵。拡大して表示したときの輪郭の手がかりに使う。
    /// 時間がかかるので、必要な区画 (Tile 画素四方) だけを計算し、同じ画像の結果はビルドの間使い回す。
    /// </summary>
    internal sealed unsafe partial class Upscaler
    {
        /// <summary>1 度に計算する区画の一辺 (元画像の画素) と、結果に影響するまわりの画素の数。</summary>
        internal const int Tile = 64, Margin = 7;
        const string ModelGuid = "7d0c5f1be8a94f0c9a3b52c1d6e4f830";

        readonly float[] _src; // 乗算済み RGBA
        readonly int _w, _h, _nx;
        readonly bool[] _done;
        /// <summary>2 倍の絵 (乗算済み RGBA。計算した区画だけ)。</summary>
        internal readonly Color32[] pixels;
        internal int Width => _w * 2;
        internal int Height => _h * 2;

        Upscaler(float[] src, int w, int h)
        {
            (_src, _w, _h, _nx) = (src, w, h, (w + Tile - 1) / Tile);
            _done = new bool[_nx * ((h + Tile - 1) / Tile)];
            pixels = new Color32[w * h * 4];
        }

        /// <summary>
        /// 乗算済み RGBA の画像の拡大。メインスレッドで呼ぶ (モデルを読むため)。モデルがなければ null。
        /// gpu: GPU で速く計算する。CPU と 1/255 ずれる画素がわずかにあるので、画質を測るときだけ使う
        /// (手がかりに使うと、その差が学習で広がり、PC によってできあがりが変わる)。
        /// </summary>
        internal static Upscaler Get(float[] src, int w, int h, bool gpu = false)
        {
            if (!LoadModel()) return null;
            string key = BuildCache.Key("upscale", w, h, BuildCache.Hash(src));
            bool has = BuildCache.TryGet(key, out Upscaler u);
            if (gpu && GpuUsable && !(has && Array.TrueForAll(u._done, d => d)))
            {
                key += "|gpu";
                has = BuildCache.TryGet(key, out u);
            }
            else gpu = false;

            if (has) return u;
            u = new Upscaler(src, w, h) { _useGpu = gpu };
            BuildCache.Put(key, u, w * h * 32L);
            return u;
        }

        /// <summary>範囲 (元画像の画素。まわりも含めて渡す) のそれぞれを使えるようにする。戻り値 = 新しく計算した区画の数。</summary>
        internal int Need(IEnumerable<RectInt> areas)
        {
            lock (_done)
            {
                var todo = new List<int>();
                foreach (var a in areas)
                    for (int y = Math.Max(0, a.yMin) / Tile; y * Tile < Math.Min(_h, a.yMax); y++)
                        for (int x = Math.Max(0, a.xMin) / Tile; x * Tile < Math.Min(_w, a.xMax); x++)
                        {
                            if (_done[y * _nx + x]) continue;
                            _done[y * _nx + x] = true;
                            todo.Add(y * _nx + x);
                        }

                if (todo.Count == 0) return 0;
                var list = todo.ToArray();
                fixed (float* s = _src, m = s_model)
                fixed (Color32* o = pixels)
                fixed (int* t = list)
                {
                    var c = new Ctx { src = (float4*)s, dst = o, model = m, tiles = t, w = _w, h = _h, nx = _nx };
                    int done = RunGpu(ref c, list.Length);
                    c.tiles = t + done;
                    if (done < list.Length) RunCpu(ref c, list.Length - done);
                }

                return list.Length;
            }
        }

        /// <summary>
        /// CPU で計算する。色違いどうしは形 (不透明度) が同じことが多いので、不透明度の絵は、まわりも含めて同じ区画の結果を使い回す
        /// (色の絵と同じだけ時間がかかる。結果は使い回さないときと同じ)。
        /// </summary>
        void RunCpu(ref Ctx c, int count)
        {
            const int Size = 4 * Tile * Tile;
            var hashes = new ulong[count];
            var ready = new byte[count];
            fixed (ulong* h = hashes)
            {
                c.hashes = h;
                BurstOps.Run(HashF, ref c, count);
            }

            string KeyOf(int i) => "upscale alpha|" + hashes[i];
            var alpha = BurstOps.Rent(count * Size);
            for (int i = 0; i < count; i++)
            {
                if (hashes[i] == 0 || !BuildCache.TryGet(KeyOf(i), out float[] hit)) continue;
                Array.Copy(hit, 0, alpha, i * Size, Size);
                ready[i] = 1;
            }

            fixed (float* a = alpha)
            fixed (byte* r = ready)
            {
                c.alpha = a;
                c.ready = r;
                c.scratch = BurstOps.Scratch.Make(UpscaleBurst.ScratchSize, count);
                BurstOps.Run(TileF, ref c, count);
                c.scratch.Free();
            }

            for (int i = 0; i < count; i++)
            {
                if (hashes[i] == 0 || ready[i] != 0) continue;
                var keep = new float[Size];
                Array.Copy(alpha, i * Size, keep, 0, Size);
                BuildCache.Put(KeyOf(i), keep, Size * 4L);
            }

            BurstOps.Return(alpha);
        }

        // ------------------------------------------------------------------ モデル (7 層。3×3 の畳み込み 6 つと、2 倍にする 4×4 の逆畳み込み)
        const int Layers = 6;
        static float[] s_model;

        static int Chan(int layer) => layer switch { 0 => 8, 1 => 16, 2 => 32, 3 => 64, 4 => 128, 5 => 128, _ => 256 };

        static bool LoadModel()
        {
            if (s_model != null) return true;
            var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(AssetDatabase.GUIDToAssetPath(ModelGuid));
            if (asset == null) return false;
            // ncnn の形式: 層ごとに、印 (4 バイト)・重み (半精度。[出力][入力][縦][横]。4 バイトにそろえる)・バイアス (単精度)
            var data = asset.bytes;
            int at = 0;
            float[] Weights(int n)
            {
                if (BitConverter.ToUInt32(data, at) != 0x01306B47) throw new InvalidOperationException("Unexpected waifu2x model format");
                at += 4;
                var v = new float[n];
                for (int i = 0; i < n; i++) v[i] = Mathf.HalfToFloat(BitConverter.ToUInt16(data, at + i * 2));
                at += (n * 2 + 3) / 4 * 4;
                return v;
            }

            // 計算の順に並べ替える: 層ごとにバイアス [出力]、重み [位置][入力][出力]。最後の層は [出力 3][位置 16][入力]
            var res = new List<float>();
            for (int l = 0; l < Layers; l++)
            {
                int real = l == 0 ? 3 : Chan(l), ci = Chan(l), co = Chan(l + 1);
                var v = Weights(co * real * 9);
                var r = new float[co + 9 * ci * co];
                Buffer.BlockCopy(data, at, r, 0, co * 4);
                at += co * 4;
                for (int o = 0; o < co; o++)
                    for (int i = 0; i < real; i++)
                        for (int k = 0; k < 9; k++)
                            r[co + (k * ci + i) * co + o] = v[(o * real + i) * 9 + k];
                res.AddRange(r);
            }

            {
                const int ci = 256;
                var v = Weights(3 * ci * 16);
                var r = new float[3 + 3 * 16 * ci];
                Buffer.BlockCopy(data, at, r, 0, 12);
                for (int o = 0; o < 3; o++)
                    for (int i = 0; i < ci; i++)
                        for (int k = 0; k < 16; k++)
                            r[3 + (o * 16 + k) * ci + i] = v[(o * ci + i) * 16 + k];
                res.AddRange(r);
            }

            s_model = res.ToArray();
            return true;
        }

        // ------------------------------------------------------------------ 計算
        struct Ctx
        {
            public float4* src;
            public Color32* dst;
            public float* model;
            public int* tiles;
            public int w, h, nx;
            // GPU で計算するときだけ: 区画ごとに 2 枚分の入力、区画の絵の番号 (Prepare では枚数、Compose では 先頭 × 2 + 不透明度があるか。-1 = 済み)、計算した絵
            public float4* input, output;
            public int* jobs;
            // CPU で計算するときだけ: 区画ごとの、不透明度のハッシュ (0 = 一様)・拡大した不透明度・それがもうあるか
            public ulong* hashes;
            public float* alpha;
            public byte* ready;
            public BurstOps.Scratch scratch;
        }

        static readonly FunctionPointer<BurstOps.Kernel> TileF = BurstOps.Compile(UpscaleBurst.RunTile);
        static readonly FunctionPointer<BurstOps.Kernel> HashF = BurstOps.Compile(UpscaleBurst.HashAlpha);
        static readonly FunctionPointer<BurstOps.Kernel> PrepareF = BurstOps.Compile(UpscaleBurst.Prepare);
        static readonly FunctionPointer<BurstOps.Kernel> ComposeF = BurstOps.Compile(UpscaleBurst.Compose);

        [BurstCompile(CompileSynchronously = true)]
        static class UpscaleBurst
        {
            const int In = Tile + 2 * Margin, N6 = In - 12, Work = N6 * N6 * 256;

            /// <summary>RunTile の作業用のメモリ: 途中の計算 2 つと、色・不透明度の絵。</summary>
            internal static long ScratchSize => Work * 8L + sizeof(float3) * Tile * Tile * 8L;

            [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Fast), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
            internal static void RunTile(void* ctx, int index)
            {
                ref var c = ref *(Ctx*)ctx;
                var src = stackalloc float4[In * In];
                if (Read(ref c, index, src, out float4 lo, out float4 hi)) return;

                float* a = (float*)c.scratch.Take(out int slot), b = a + Work;
                var rgb = (float3*)(b + Work);
                bool flatAlpha = hi.w - lo.w < 0.5f / 255f;
                Color(src, a);
                Net(c.model, a, b, rgb);
                float* al = c.alpha + (long)index * 4 * Tile * Tile;
                if (!flatAlpha && c.ready[index] == 0)
                {
                    // 不透明度は、灰色の絵として別に拡大する
                    var gray = rgb + Tile * Tile * 4;
                    Alpha(src, a);
                    Net(c.model, a, b, gray);
                    for (int i = 0; i < 4 * Tile * Tile; i++) al[i] = math.csum(gray[i]) / 3;
                }

                Area(ref c, index, out int ox, out int oy, out int outW, out int outH);
                for (int y = 0; y < outH; y++)
                    for (int x = 0; x < outW; x++)
                    {
                        int i = y * Tile * 2 + x;
                        c.dst[(oy + y) * c.w * 2 + ox + x] = Join(rgb[i], flatAlpha ? lo.w : al[i]);
                    }

                c.scratch.Give(slot);
            }

            /// <summary>区画の不透明度 (まわりも含む) のハッシュ。一様なら 0。</summary>
            [BurstCompile(CompileSynchronously = true), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
            internal static void HashAlpha(void* ctx, int index)
            {
                ref var c = ref *(Ctx*)ctx;
                int tx = c.tiles[index] % c.nx * Tile, ty = c.tiles[index] / c.nx * Tile;
                float lo = 2, hi = -1;
                ulong h = 0xCBF29CE484222325UL;
                for (int y = 0; y < In; y++)
                    for (int x = 0; x < In; x++)
                    {
                        float v = c.src[math.clamp(ty + y - Margin, 0, c.h - 1) * c.w + math.clamp(tx + x - Margin, 0, c.w - 1)].w;
                        lo = math.min(lo, v);
                        hi = math.max(hi, v);
                        h = (h ^ math.asuint(v)) * 0x9E3779B97F4A7C15UL;
                        h ^= h >> 31;
                    }

                c.hashes[index] = hi - lo < 0.5f / 255f ? 0 : h | 1;
            }

            /// <summary>区画の、2 倍の絵の中での範囲。</summary>
            static void Area(ref Ctx c, int index, out int x, out int y, out int w, out int h)
            {
                int tx = c.tiles[index] % c.nx * Tile, ty = c.tiles[index] / c.nx * Tile;
                x = tx * 2;
                y = ty * 2;
                w = math.min(Tile, c.w - tx) * 2;
                h = math.min(Tile, c.h - ty) * 2;
            }

            /// <summary>まわりも含めて区画を読む。全部同じ色 (透明な所など) なら、塗って true。</summary>
            static bool Read(ref Ctx c, int index, float4* src, out float4 lo, out float4 hi)
            {
                int tx = c.tiles[index] % c.nx * Tile, ty = c.tiles[index] / c.nx * Tile;
                lo = 2;
                hi = -1;
                for (int y = 0; y < In; y++)
                    for (int x = 0; x < In; x++)
                    {
                        // 画像の外は端の画素
                        float4 v = c.src[math.clamp(ty + y - Margin, 0, c.h - 1) * c.w + math.clamp(tx + x - Margin, 0, c.w - 1)];
                        src[y * In + x] = v;
                        lo = math.min(lo, v);
                        hi = math.max(hi, v);
                    }

                if (!math.all(hi - lo < 0.5f / 255f)) return false;
                Area(ref c, index, out int ox, out int oy, out int outW, out int outH);
                Color32 one = To8((lo + hi) * 0.5f);
                for (int y = 0; y < outH; y++)
                    for (int x = 0; x < outW; x++) c.dst[(oy + y) * c.w * 2 + ox + x] = one;
                return true;
            }

            /// <summary>GPU で計算する絵を用意する (色と、一様でなければ不透明度)。</summary>
            [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Fast), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
            internal static void Prepare(void* ctx, int index)
            {
                ref var c = ref *(Ctx*)ctx;
                var src = stackalloc float4[In * In];
                c.jobs[index] = 0;
                if (Read(ref c, index, src, out float4 lo, out float4 hi)) return;
                float4* to = c.input + index * 4 * In * In;
                Color(src, (float*)to);
                c.jobs[index] = 1;
                if (hi.w - lo.w < 0.5f / 255f) return;
                Alpha(src, (float*)(to + 2 * In * In));
                c.jobs[index] = 2;
            }

            /// <summary>GPU で計算した絵を 8 ビットにまとめる。</summary>
            [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Fast), MonoPInvokeCallback(typeof(BurstOps.Kernel))]
            internal static void Compose(void* ctx, int index)
            {
                ref var c = ref *(Ctx*)ctx;
                int job = c.jobs[index];
                if (job < 0) return;
                Area(ref c, index, out int ox, out int oy, out int outW, out int outH);
                const int Size = 4 * Tile * Tile;
                float4* rgb = c.output + (job >> 1) * Size, al = (job & 1) != 0 ? rgb + Size : null;
                float flat = 0;
                if (al == null)
                {
                    float lo = 2;
                    for (int y = 0; y < In; y++)
                        for (int x = 0; x < In; x++)
                            lo = math.min(lo, c.src[math.clamp(oy / 2 + y - Margin, 0, c.h - 1) * c.w + math.clamp(ox / 2 + x - Margin, 0, c.w - 1)].w);
                    flat = lo;
                }

                for (int y = 0; y < outH; y++)
                    for (int x = 0; x < outW; x++)
                    {
                        int i = y * Tile * 2 + x;
                        c.dst[(oy + y) * c.w * 2 + ox + x] = Join(rgb[i].xyz, al == null ? flat : math.csum(al[i].xyz) / 3);
                    }
            }

            static Color32 Join(float3 rgb, float alpha)
            {
                alpha = math.saturate(alpha);
                return To8(new float4(math.saturate(rgb) * alpha, alpha));
            }

            /// <summary>不透明度を、灰色の絵として並べる。</summary>
            static void Alpha(float4* src, float* a)
            {
                UnsafeUtility.MemClear(a, In * In * 8 * 4L);
                for (int i = 0; i < In * In; i++) a[i * 8] = a[i * 8 + 1] = a[i * 8 + 2] = src[i].w;
            }

            static Color32 To8(float4 v)
            {
                int4 i = (int4)math.round(math.saturate(v) * 255);
                return new Color32((byte)i.x, (byte)i.y, (byte)i.z, (byte)i.w);
            }

            /// <summary>乗算を戻した色を 8 チャンネル (使うのは 3 つ) で並べる。透明な画素は、まわりの色を広げて埋める (輪郭に黒がにじまないように)。</summary>
            static void Color(float4* src, float* a)
            {
                UnsafeUtility.MemClear(a, In * In * 8 * 4L);
                var known = stackalloc byte[In * In];
                float3 sum = 0;
                float cnt = 0;
                bool hole = false;
                for (int i = 0; i < In * In; i++)
                {
                    var v = src[i];
                    if (v.w < 0.5f / 255f)
                    {
                        hole = true;
                        known[i] = 0;
                        continue;
                    }

                    known[i] = 1;
                    float3 col = math.saturate(v.xyz / v.w);
                    a[i * 8] = col.x;
                    a[i * 8 + 1] = col.y;
                    a[i * 8 + 2] = col.z;
                    sum += col * v.w;
                    cnt += v.w;
                }

                if (!hole) return;
                float3 mean = cnt > 0 ? sum / cnt : 0;
                for (byte pass = 1; pass <= 2 * Margin + 1; pass++)
                    for (int y = 0; y < In; y++)
                        for (int x = 0; x < In; x++)
                        {
                            int i = y * In + x;
                            if (known[i] != 0) continue;
                            float3 s = 0;
                            int n = 0;
                            for (int v = math.max(0, y - 1); v <= math.min(In - 1, y + 1); v++)
                                for (int u = math.max(0, x - 1); u <= math.min(In - 1, x + 1); u++)
                                {
                                    int j = v * In + u;
                                    if (known[j] == 0 || known[j] > pass) continue;
                                    s += new float3(a[j * 8], a[j * 8 + 1], a[j * 8 + 2]);
                                    n++;
                                }

                            if (n == 0 && pass <= 2 * Margin) continue;
                            s = n > 0 ? s / n : mean;
                            a[i * 8] = s.x;
                            a[i * 8 + 1] = s.y;
                            a[i * 8 + 2] = s.z;
                            known[i] = (byte)(pass + 1);
                        }
            }

            /// <summary>a = 入力 (In × In × 8。壊れる)、b = 作業用、dst = 2 Tile × 2 Tile。</summary>
            static void Net(float* m, float* a, float* b, float3* dst)
            {
                int n = In, ci = 8;
                for (int l = 0; l < Layers; l++)
                {
                    int co = l == 5 ? 256 : l >= 3 ? 128 : 16 << l;
                    Conv(m, a, n, ci, b, co);
                    m += co + 9 * ci * co;
                    float* t = a;
                    a = b;
                    b = t;
                    n -= 2;
                    ci = co;
                }

                // 逆畳み込み (4×4、間隔 2、まわり 3 画素を捨てる)
                const int D = 2 * Tile;
                float3 bias = new float3(m[0], m[1], m[2]);
                m += 3;
                for (int i = 0; i < D * D; i++) dst[i] = bias;
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                        for (int k = 0; k < 16; k++)
                        {
                            int X = 2 * x + k % 4 - 3, Y = 2 * y + k / 4 - 3;
                            if (X < 0 || Y < 0 || X >= D || Y >= D) continue;
                            float* p = a + (y * n + x) * 256;
                            dst[Y * D + X] += new float3(Dot(p, m + k * 256), Dot(p, m + (16 + k) * 256), Dot(p, m + (32 + k) * 256));
                        }
            }

            static float Dot([NoAlias] float* a, [NoAlias] float* b)
            {
                float s = 0;
                for (int i = 0; i < 256; i++) s += a[i] * b[i];
                return s;
            }

            /// <summary>3×3 の畳み込みと、負の側を 0.1 倍にする活性化。重みがキャッシュに収まるよう、入力 8 チャンネルずつ、横 16 画素ずつ足していく。</summary>
            static void Conv([NoAlias] float* m, [NoAlias] float* src, int n, int ci, [NoAlias] float* dst, int co)
            {
                const int Seg = 16;
                float* bias = m, w = m + co;
                int nd = n - 2;
                for (int y = 0; y < nd; y++)
                    for (int x0 = 0; x0 < nd; x0 += Seg)
                    {
                        int len = math.min(Seg, nd - x0);
                        float* row = dst + (y * nd + x0) * co;
                        for (int x = 0; x < len; x++) UnsafeUtility.MemCpy(row + x * co, bias, co * 4L);
                        for (int k = 0; k < 9; k++)
                            for (int c = 0; c < ci; c += 8)
                            {
                                float* wp = w + (k * ci + c) * co, sp = src + ((y + k / 3) * n + x0 + k % 3) * ci + c;
                                for (int x = 0; x < len; x++) Mac(row + x * co, wp, sp + x * ci, co);
                            }

                        for (int i = 0; i < len * co; i++) row[i] = math.max(row[i], row[i] * 0.1f);
                    }
            }

            static void Mac([NoAlias] float* o, [NoAlias] float* w, [NoAlias] float* s, int co)
            {
                Hint.Assume(co >= 16 && co % 16 == 0);
                float a0 = s[0], a1 = s[1], a2 = s[2], a3 = s[3], a4 = s[4], a5 = s[5], a6 = s[6], a7 = s[7];
                float* w1 = w + co, w2 = w1 + co, w3 = w2 + co, w4 = w3 + co, w5 = w4 + co, w6 = w5 + co, w7 = w6 + co;
                for (int i = 0; i < co; i++)
                    o[i] += a0 * w[i] + a1 * w1[i] + a2 * w2[i] + a3 * w3[i] + a4 * w4[i] + a5 * w5[i] + a6 * w6[i] + a7 * w7[i];
            }
        }
    }
}
