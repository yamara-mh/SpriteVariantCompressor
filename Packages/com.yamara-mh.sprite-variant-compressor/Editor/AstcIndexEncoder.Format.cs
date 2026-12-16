using System;
using System.Collections.Generic;
using System.Linq;

namespace SpriteVariantCompressor.Editor
{
    // ASTC のブロックの書式 (Khronos Data Format Specification の ASTC LDR 2D): 整数列の符号・量子化の表・ブロックモード・領域の分け方
    static partial class AstcIndexEncoder
    {
        // ---------------------------------------------------------------- 整数列の符号 (BISE)
        struct Range { public int levels, bits, trits, quints; }

        static Range MakeRange(int levels)
        {
            int t = 0, q = 0, b = 0, l = levels;
            if (l % 3 == 0) { t = 1; l /= 3; }
            else if (l % 5 == 0) { q = 1; l /= 5; }
            while (l > 1) { l >>= 1; b++; }
            return new Range { levels = levels, bits = b, trits = t, quints = q };
        }

        static int IseBits(Range r, int n) => r.bits * n + (r.trits != 0 ? (8 * n + 4) / 5 : 0) + (r.quints != 0 ? (7 * n + 2) / 3 : 0);

        static readonly int[] TritCode = BuildTrit(), QuintCode = BuildQuint();

        static int[] BuildTrit()
        {
            var r = Enumerable.Repeat(-1, 243).ToArray();
            for (int T = 0; T < 256; T++)
            {
                int B(int i) => (T >> i) & 1;
                int c, t0, t1, t2, t3, t4;
                if (((T >> 2) & 7) == 7) { c = ((T >> 5) << 2) | (T & 3); t4 = t3 = 2; }
                else
                {
                    c = T & 31;
                    if (((T >> 5) & 3) == 3) { t4 = 2; t3 = B(7); }
                    else { t4 = B(7); t3 = (T >> 5) & 3; }
                }

                int C(int i) => (c >> i) & 1;
                if ((c & 3) == 3) { t2 = 2; t1 = C(4); t0 = (C(3) << 1) | (C(2) & ~C(3) & 1); }
                else if (((c >> 2) & 3) == 3) { t2 = 2; t1 = 2; t0 = c & 3; }
                else { t2 = C(4); t1 = (c >> 2) & 3; t0 = (C(1) << 1) | (C(0) & ~C(1) & 1); }
                int k = t0 + 3 * (t1 + 3 * (t2 + 3 * (t3 + 3 * t4)));
                if (r[k] < 0) r[k] = T;
            }

            return r;
        }

        static int[] BuildQuint()
        {
            var r = Enumerable.Repeat(-1, 125).ToArray();
            for (int Q = 0; Q < 128; Q++)
            {
                int B(int i) => (Q >> i) & 1;
                int q0, q1, q2;
                if (((Q >> 1) & 3) == 3 && ((Q >> 5) & 3) == 0)
                {
                    q2 = (B(0) << 2) | ((B(4) & ~B(0) & 1) << 1) | (B(3) & ~B(0) & 1);
                    q1 = q0 = 4;
                }
                else
                {
                    int c;
                    if (((Q >> 1) & 3) == 3) { q2 = 4; c = (((Q >> 3) & 3) << 3) | ((~(Q >> 5) & 3) << 1) | B(0); }
                    else { q2 = (Q >> 5) & 3; c = Q & 31; }
                    if ((c & 7) == 5) { q1 = 4; q0 = (c >> 3) & 3; }
                    else { q1 = (c >> 3) & 3; q0 = c & 7; }
                }

                if (q0 > 4 || q1 > 4 || q2 > 4) continue;
                int k = q0 + 5 * (q1 + 5 * q2);
                if (r[k] < 0) r[k] = Q;
            }

            return r;
        }

        struct Bits
        {
            public ulong lo, hi;

            public void Put(int pos, int v, int n)
            {
                for (int i = 0; i < n; i++, pos++)
                    if (((v >> i) & 1) != 0)
                    {
                        if (pos < 64) lo |= 1UL << pos;
                        else if (pos < 128) hi |= 1UL << (pos - 64);
                    }
            }

            public int Get(int pos) => pos < 64 ? (int)(lo >> pos) & 1 : (int)(hi >> (pos - 64)) & 1;
        }

        static void WriteIse(ref Bits o, int pos, Range r, int[] v, int n)
        {
            int end = pos + IseBits(r, n), mask = (1 << r.bits) - 1;
            if (r.trits == 0 && r.quints == 0)
            {
                for (int i = 0; i < n; i++, pos += r.bits) o.Put(pos, v[i], r.bits);
                return;
            }

            int step = r.trits != 0 ? 5 : 3;
            for (int i = 0; i < n; i += step)
            {
                int k = 0;
                for (int j = step - 1; j >= 0; j--) k = k * (r.trits != 0 ? 3 : 5) + (i + j < n ? v[i + j] >> r.bits : 0);
                int code = r.trits != 0 ? TritCode[k] : QuintCode[k];
                for (int j = 0; j < step; j++)
                {
                    Clip(ref o, ref pos, i + j < n ? v[i + j] & mask : 0, r.bits, end);
                    int nb = r.trits != 0 ? (j == 0 || j == 1 || j == 3 ? 2 : 1) : (j == 0 ? 3 : 2);
                    // trit は T0T1 | T2T3 | T4 | T5T6 | T7、quint は Q0Q1Q2 | Q3Q4 | Q5Q6
                    Clip(ref o, ref pos, code & ((1 << nb) - 1), nb, end);
                    code >>= nb;
                }
            }
        }

        static void Clip(ref Bits o, ref int pos, int v, int n, int end)
        {
            o.Put(pos, v, Math.Max(0, Math.Min(n, end - pos)));
            pos += n;
        }

        // ---------------------------------------------------------------- 量子化の表 (値の小さい順: 展開した値と符号)
        sealed class Quant
        {
            public Range range;
            public int[] value, code; // 小さい順
            public int[] nearest;     // 0..max → 順位
        }

        static int Unquant(Range r, int v, bool weight)
        {
            int b = r.bits, m = v & ((1 << b) - 1), d = v >> b;
            if (r.trits == 0 && r.quints == 0)
            {
                int to = weight ? 6 : 8, x = 0, have = 0;
                while (have < to)
                {
                    int take = Math.Min(b, to - have);
                    x = (x << take) | (m >> (b - take));
                    have += take;
                }

                return x;
            }

            if (weight && b == 0) return r.trits != 0 ? new[] { 0, 32, 63 }[d] : new[] { 0, 16, 32, 47, 63 }[d];
            int a = m & 1, b1 = (m >> 1) & 1, c1 = (m >> 2) & 1, d1 = (m >> 3) & 1, e1 = (m >> 4) & 1, f1 = (m >> 5) & 1;
            int B = 0, C;
            if (weight)
            {
                int A = a != 0 ? 127 : 0;
                if (r.trits != 0)
                {
                    C = b == 1 ? 50 : b == 2 ? 23 : 11;
                    if (b == 2) B = b1 * 0b1000101;
                    if (b == 3) B = c1 * 0b1000010 | b1 * 0b0100001;
                }
                else
                {
                    C = b == 1 ? 28 : 13;
                    if (b == 2) B = b1 * 0b1000010;
                }

                int T = (d * C + B) ^ A;
                return (A & 0x20) | (T >> 2);
            }
            else
            {
                int A = a != 0 ? 511 : 0;
                if (r.trits != 0)
                {
                    C = new[] { 0, 204, 93, 44, 22, 11, 5 }[b];
                    if (b == 2) B = b1 * 0b100010110;
                    if (b == 3) B = c1 * 0b100001010 | b1 * 0b010000101;
                    if (b == 4) B = d1 * 0b100000100 | c1 * 0b010000010 | b1 * 0b001000001;
                    if (b == 5) B = e1 * 0b100000010 | d1 * 0b010000001 | c1 * 0b001000000 | b1 * 0b000100000;
                    if (b == 6) B = f1 * 0b100000001 | e1 * 0b010000000 | d1 * 0b001000000 | c1 * 0b000100000 | b1 * 0b000010000;
                }
                else
                {
                    C = new[] { 0, 113, 54, 26, 13, 6 }[b];
                    if (b == 2) B = b1 * 0b100001100;
                    if (b == 3) B = c1 * 0b100000101 | b1 * 0b010000010;
                    if (b == 4) B = d1 * 0b100000010 | c1 * 0b010000001 | b1 * 0b001000000;
                    if (b == 5) B = e1 * 0b100000001 | d1 * 0b010000000 | c1 * 0b001000000 | b1 * 0b000100000;
                }

                int T = (d * C + B) ^ A;
                return (A & 0x80) | (T >> 2);
            }
        }

        static Quant MakeQuant(int levels, bool weight)
        {
            var r = MakeRange(levels);
            var l = Enumerable.Range(0, levels).Select(c =>
            {
                int u = Unquant(r, c, weight);
                return (v: weight && u > 32 ? u + 1 : u, c);
            }).OrderBy(x => x.v).ToArray();
            var value = l.Select(x => x.v).ToArray();
            return new Quant
            {
                range = r, value = value, code = l.Select(x => x.c).ToArray(),
                nearest = Enumerable.Range(0, weight ? 65 : 256).Select(v => Enumerable.Range(0, levels).OrderBy(i => Math.Abs(value[i] - v)).First()).ToArray(),
            };
        }

        static readonly int[] WeightLevels = { 2, 3, 4, 5, 6, 8, 10, 12, 16, 20, 24, 32 };
        static readonly int[] ColorLevels = { 6, 8, 10, 12, 16, 20, 24, 32, 40, 48, 64, 80, 96, 128, 160, 192, 256 };
        static readonly Quant[] WQ = WeightLevels.Select(l => MakeQuant(l, true)).ToArray();
        static readonly Quant[] CQ = ColorLevels.Select(l => MakeQuant(l, false)).ToArray();

        /// <summary>
        /// 展開した 16 ビットの値 → 8 ビット。書式どおり、C / 65536 を半精度の浮動小数 (0 方向へ丸め) にしてから 8 ビットへ丸める (Unity の展開と同じ値)。
        /// </summary>
        static readonly byte[] Unorm = Enumerable.Range(0, 65536).Select(c =>
        {
            if (c == 65535) return (byte)255;
            int drop = 0;
            while (c >> drop >= 2048) drop++;
            return (byte)((c >> drop << drop) / 65536.0 * 255 + 0.5);
        }).ToArray();

        // ---------------------------------------------------------------- ブロックの形
        sealed class Config
        {
            public int mode, gw, gh, planes, parts;
            public Quant w, c;
            public int wbits, n;      // 重みの格子の点の数 (1 面)
            public int[] gi, gf;      // 画素 → 格子の点 4 つと重み (16 分の)
            public int[][] uses;      // 格子の点 → 影響する画素
            public float[][] useF;    // その影響の強さの 2 乗
        }

        static bool DecodeMode(int m, out int w, out int h, out int levels, out bool dual)
        {
            w = h = levels = 0;
            dual = false;
            int Bt(int i) => (m >> i) & 1;
            int r, A = (m >> 5) & 3, B = (m >> 7) & 3, H = Bt(9), D = Bt(10);
            if ((m & 3) != 0)
            {
                r = Bt(4) | (m & 3) << 1;
                switch ((m >> 2) & 3)
                {
                    case 0: w = B + 4; h = A + 2; break;
                    case 1: w = B + 8; h = A + 2; break;
                    case 2: w = A + 2; h = B + 8; break;
                    default:
                        if (Bt(8) == 0) { w = A + 2; h = Bt(7) + 6; }
                        else { w = Bt(7) + 2; h = A + 2; }
                        break;
                }
            }
            else
            {
                if ((m & 15) == 0) return false;
                r = Bt(4) | ((m >> 2) & 3) << 1;
                switch (B)
                {
                    case 0: w = 12; h = A + 2; break;
                    case 1: w = A + 2; h = 12; break;
                    case 2: w = A + 6; h = ((m >> 9) & 3) + 6; H = D = 0; break;
                    default:
                        if (A == 0) { w = 6; h = 10; }
                        else if (A == 1) { w = 10; h = 6; }
                        else return false;
                        break;
                }
            }

            if (r < 2) return false;
            levels = WeightLevels[r - 2 + H * 6];
            dual = D != 0;
            return true;
        }

        static readonly Dictionary<int, Config[]> s_configs = new Dictionary<int, Config[]>();

        /// <summary>ブロックの大きさ bs で使える形の一覧。</summary>
        static Config[] Configs(int bs)
        {
            lock (s_configs)
            {
                if (s_configs.TryGetValue(bs, out var hit)) return hit;
                var list = new List<Config>();
                var seen = new HashSet<(int, int, int, bool)>();
                for (int m = 0; m < 2048; m++)
                {
                    if (!DecodeMode(m, out int w, out int h, out int lv, out bool dual) || w > bs || h > bs || !seen.Add((w, h, lv, dual))) continue;
                    var wq = WQ[Array.IndexOf(WeightLevels, lv)];
                    int planes = dual ? 2 : 1, n = w * h;
                    if (n * planes > 64) continue;
                    int bits = IseBits(wq.range, n * planes);
                    if (bits < 24 || bits > 96) continue;
                    for (int parts = 1; parts <= 2; parts++)
                    {
                        // 端の色は、残ったビットに入る一番細かい段で持つ (書式で決まっている)
                        int left = 128 - bits - (dual ? 2 : 0) - (parts == 1 ? 17 : 29);
                        Quant cq = null;
                        foreach (var q in CQ)
                            if (IseBits(q.range, 4 * parts) <= left) cq = q;
                        if (cq == null) continue;
                        list.Add(MakeConfig(bs, m, w, h, planes, parts, wq, cq, bits));
                    }
                }

                return s_configs[bs] = list.ToArray();
            }
        }

        static Config MakeConfig(int bs, int mode, int w, int h, int planes, int parts, Quant wq, Quant cq, int bits)
        {
            int n = w * h;
            var c = new Config { mode = mode, gw = w, gh = h, planes = planes, parts = parts, w = wq, c = cq, wbits = bits, n = n, gi = new int[bs * bs * 4], gf = new int[bs * bs * 4] };
            var uses = Enumerable.Range(0, n).Select(g => new List<int>()).ToArray();
            var useF = Enumerable.Range(0, n).Select(g => new List<float>()).ToArray();
            int ds = (1024 + bs / 2) / (bs - 1);
            for (int y = 0; y < bs; y++)
                for (int x = 0; x < bs; x++)
                {
                    int gs = (ds * x * (w - 1) + 32) >> 6, gt = (ds * y * (h - 1) + 32) >> 6;
                    int js = gs >> 4, fs = gs & 15, jt = gt >> 4, ft = gt & 15;
                    int w11 = (fs * ft + 8) >> 4, t = y * bs + x, v0 = jt * w + js;
                    int[] id = { v0, v0 + 1, v0 + w, v0 + w + 1 }, f = { 16 - fs - ft + w11, fs - w11, ft - w11, w11 };
                    for (int i = 0; i < 4; i++)
                    {
                        if (f[i] <= 0 || id[i] >= n) continue;
                        c.gf[t * 4 + i] = f[i];
                        c.gi[t * 4 + i] = id[i];
                        uses[id[i]].Add(t);
                        useF[id[i]].Add(f[i] * f[i]);
                    }
                }

            c.uses = uses.Select(l => l.ToArray()).ToArray();
            c.useF = useF.Select(l => l.ToArray()).ToArray();
            return c;
        }

        // ---------------------------------------------------------------- 領域 2 つの分け方 (1024 通り)
        static readonly Dictionary<int, (int seed, ulong a, ulong b)[]> s_parts = new Dictionary<int, (int seed, ulong a, ulong b)[]>();

        static uint Hash52(uint p)
        {
            p ^= p >> 15; p -= p << 17; p += p << 7; p += p << 4; p ^= p >> 5; p += p << 16;
            p ^= p >> 7; p ^= p >> 3; p ^= p << 6; p ^= p >> 17;
            return p;
        }

        static int PartitionOf2(int seed, int x, int y, bool small)
        {
            if (small) { x <<= 1; y <<= 1; }
            seed += 1024;
            uint rn = Hash52((uint)seed);
            int S(int sh) { int v = (int)((rn >> sh) & 15); return v * v; }
            int s1 = S(0), s2 = S(4), s3 = S(8), s4 = S(12);
            int sh1, sh2;
            if ((seed & 1) != 0) { sh1 = (seed & 2) != 0 ? 4 : 5; sh2 = 5; }
            else { sh1 = 5; sh2 = (seed & 2) != 0 ? 4 : 5; }
            s1 >>= sh1; s2 >>= sh2; s3 >>= sh1; s4 >>= sh2;
            int a = (int)((s1 * x + s2 * y + (int)(rn >> 14)) & 63), b = (int)((s3 * x + s4 * y + (int)(rn >> 10)) & 63);
            return a >= b ? 0 : 1;
        }

        /// <summary>領域 2 つの分け方 (画素のビットの並び。128 画素まで)。同じ分け方は 1 つだけ。</summary>
        static (int seed, ulong a, ulong b)[] Partitions(int bs)
        {
            lock (s_parts)
            {
                if (s_parts.TryGetValue(bs, out var hit)) return hit;
                var l = new List<(int seed, ulong a, ulong b)>();
                var seen = new HashSet<string>();
                for (int s = 0; s < 1024; s++)
                {
                    var bits = Enumerable.Range(0, bs * bs).Select(t => PartitionOf2(s, t % bs, t / bs, bs * bs < 31)).ToArray();
                    int sum = bits.Sum();
                    if (sum == 0 || sum == bits.Length) continue;
                    if (!seen.Add(string.Concat(bits.Select(b => b ^ bits[0])))) continue;
                    ulong lo = 0, hi = 0;
                    for (int t = 0; t < Math.Min(128, bits.Length); t++)
                    {
                        if (bits[t] == 0) continue;
                        if (t < 64) lo |= 1UL << t;
                        else hi |= 1UL << (t - 64);
                    }

                    l.Add((s, lo, hi));
                }

                return s_parts[bs] = l.ToArray();
            }
        }

        static int Pop(ulong v)
        {
            v -= (v >> 1) & 0x5555555555555555UL;
            v = (v & 0x3333333333333333UL) + ((v >> 2) & 0x3333333333333333UL);
            return (int)((((v + (v >> 4)) & 0x0F0F0F0F0F0F0F0FUL) * 0x0101010101010101UL) >> 56);
        }

        /// <summary>一番良かったものを 16 バイトのブロックに書く。</summary>
        static void Write(Work k, byte[] raw, int o)
        {
            var c = k.bestC;
            var z = new Bits();
            z.Put(0, c.mode, 11);
            z.Put(11, c.parts - 1, 2);
            int start;
            if (c.parts == 1)
            {
                z.Put(13, 4, 4); // 輝度 + アルファを直接
                start = 17;
            }
            else
            {
                z.Put(13, k.bestSeed, 10);
                z.Put(23, 4 << 2, 6); // 領域で共通の方式
                start = 29;
            }

            var ev = new int[4 * c.parts];
            for (int i = 0; i < ev.Length; i++) ev[i] = c.c.code[k.best_ep[i]];
            WriteIse(ref z, start, c.c.range, ev, ev.Length);
            var wv = new int[c.n * c.planes];
            for (int g = 0; g < c.n; g++)
                for (int p = 0; p < c.planes; p++) wv[g * c.planes + p] = c.w.code[k.best_wt[p * c.n + g]];
            var wb = new Bits();
            WriteIse(ref wb, 0, c.w.range, wv, wv.Length);
            for (int i = 0; i < c.wbits; i++) z.Put(127 - i, wb.Get(i), 1); // 重みは後ろから逆順
            if (c.planes == 2) z.Put(128 - c.wbits - 2, 3, 2); // 2 面目はアルファ
            for (int i = 0; i < 8; i++)
            {
                raw[o + i] = (byte)(z.lo >> (i * 8));
                raw[o + 8 + i] = (byte)(z.hi >> (i * 8));
            }
        }
    }
}
