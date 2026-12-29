using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 元画像の手直し 1 つ (エージェント用 API で編集)。座標は画像座標 (元画像の左上が原点、下が正。画素単位)。
    /// 元画像のファイルは変えず、ビルドで読み込んだ直後 (縮小・waifu2x より前) に、書いた順に当てる。
    /// </summary>
    [Serializable]
    public sealed class SVCRetouch
    {
        /// <summary>
        /// erase = 汚れを消す (まわりの色・線をつないで埋める) / flatten = ディザ・ざらつきを均す / smooth = 階段・点線になった輪郭を、線の向きを自動で求めてならす /
        /// line = (x, y)〜(x2, y2) の線に沿ってならす / paint = 1 色で塗る / clone = 別の所から写す / emphasize = 小さな文字・点を、背景との差を強めてはっきりさせる / keep = 自動の線ならしをしない /
        /// magnify = 絵は変えず、そこのブロックを拡大記録する (「複雑な箇所を拡大記録」がオンのとき) /
        /// own = 絵は変えず、そこを色違い variant 特有のブロックにする
        /// </summary>
        public string tool = "erase";
        public float x, y;
        public int w = 1, h = 1;
        /// <summary>line の終点。</summary>
        public float x2, y2;
        /// <summary>line = 線の幅 (画素、既定 3)。</summary>
        public float width = 3;
        /// <summary>erase = 埋めた色との差がこれより小さい画素は残す (0〜1、0 = 全部埋める)。flatten = 均す色の差 (0〜1、0 なら 0.06)。</summary>
        public float tolerance;
        /// <summary>かける強さ (0〜1)。</summary>
        public float strength = 1;
        /// <summary>clone = 写す元の左上。paint = 色を取る画素 (color が空のとき)。</summary>
        public int sx = -1, sy = -1;
        /// <summary>paint の色 (#RRGGBB)。</summary>
        public string color = "";
        /// <summary>かける色違いの番号 (−1 = 全部)。</summary>
        public int variant = -1;
        /// <summary>何を直すかのメモ (結果には関わらない)。</summary>
        public string note = "";
        /// <summary>誰が入れたか (ai = ビルドのときに AI が入れた。AI に頼み直すと入れ替わる)。</summary>
        public string by = "";

        /// <summary>元画像の色を変える道具か (keep・magnify・own は記録のしかただけを変える)。</summary>
        internal bool Paints => tool != "keep" && tool != "magnify" && tool != "own";

        public SVCRetouch Clone() => (SVCRetouch)MemberwiseClone();
    }

    /// <summary>元画像の手直しの計算。</summary>
    internal static class Retouch
    {
        static readonly string[] Tools = { "erase", "flatten", "smooth", "line", "paint", "clone", "emphasize", "keep", "magnify", "own" };

        /// <summary>おかしな指定の説明 (null = 問題なし)。</summary>
        internal static string Check(SVCRetouch r, int W, int H)
        {
            if (Array.IndexOf(Tools, r.tool) < 0) return $"unknown tool '{r.tool}' ({string.Join(" / ", Tools)})";
            if (r.x < 0 || r.y < 0 || r.x >= W || r.y >= H) return $"({r.x}, {r.y}) is outside the image ({W}x{H})";
            if (r.tool == "line") return r.x2 == r.x && r.y2 == r.y ? "line needs x2, y2" : null;
            if (r.w < 1 || r.h < 1) return "w, h must be 1 or more";
            if (r.tool == "erase" && Math.Min(r.w, r.h) > 24) return "erase is for small spots: the shorter side must be 24 px or less";
            if (r.tool == "clone" && (r.sx < 0 || r.sy < 0 || r.sx + r.w > W || r.sy + r.h > H)) return "clone needs sx, sy inside the image";
            if (r.tool == "paint" && !ColorUtility.TryParseHtmlString(r.color, out _) && (r.sx < 0 || r.sy < 0 || r.sx >= W || r.sy >= H)) return "paint needs color (#RRGGBB) or sx, sy";
            return null;
        }

        /// <summary>色違い k の画像 (左下から) に当てた、新しい画像。当てるものがなければ px をそのまま返す。</summary>
        internal static Color32[] Apply(Color32[] px, int W, int H, IList<SVCRetouch> items, int k)
        {
            var use = items?.Where(r => (r.variant < 0 || r.variant == k) && r.Paints && r.strength > 0 && Check(r, W, H) == null).ToList();
            if (use == null || use.Count == 0) return px;
            // 乗算済み RGBA。上下を画像座標に合わせる
            var f = new Vector4[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    var c = px[(H - 1 - y) * W + x];
                    float a = c.a / 255f;
                    f[y * W + x] = new Vector4(c.r / 255f * a, c.g / 255f * a, c.b / 255f * a, a);
                }

            var before = (Vector4[])f.Clone();
            foreach (var r in use)
            {
                int x0 = (int)r.x, y0 = (int)r.y;
                var area = new RectInt(x0, y0, Math.Min(r.w, W - x0), Math.Min(r.h, H - y0));
                switch (r.tool)
                {
                    case "erase": Erase(f, W, H, area, r); break;
                    case "flatten": Flatten(f, W, H, area, r); break;
                    case "smooth": Smooth(f, W, H, area, r); break;
                    case "line": Line(f, W, H, r); break;
                    case "emphasize": Emphasize(f, W, H, area, r); break;
                    default: Copy(f, W, H, area, r); break;
                }
            }

            // 変わった画素だけ書き換える (ほかは 1 段階もずらさない)
            var res = (Color32[])px.Clone();
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    var v = f[y * W + x];
                    if (v == before[y * W + x]) continue;
                    float a = Mathf.Clamp01(v.w);
                    byte B(float c) => (byte)Mathf.RoundToInt(Mathf.Clamp01(a > 0 ? c / a : 0) * 255);
                    res[(H - 1 - y) * W + x] = new Color32(B(v.x), B(v.y), B(v.z), (byte)Mathf.RoundToInt(a * 255));
                }

            return res;
        }

        /// <summary>自動の線ならし (EdgeSmooth) をしない画素 (左下から。null = なし)。</summary>
        internal static bool[] Keep(int W, int H, IList<SVCRetouch> items, int k)
        {
            bool[] m = null;
            foreach (var r in items ?? Array.Empty<SVCRetouch>())
            {
                if (r.tool != "keep" || r.variant >= 0 && r.variant != k || Check(r, W, H) != null) continue;
                m ??= new bool[W * H];
                for (int y = (int)r.y; y < Math.Min(H, (int)r.y + r.h); y++)
                    for (int x = (int)r.x; x < Math.Min(W, (int)r.x + r.w); x++) m[(H - 1 - y) * W + x] = true;
            }

            return m;
        }

        /// <summary>拡大記録するように指定された範囲 (画像座標)。</summary>
        internal static IEnumerable<RectInt> Magnify(int W, int H, IList<SVCRetouch> items, int k) => Rects("magnify", W, H, items, k);

        /// <summary>道具 tool で指定された範囲 (画像座標)。</summary>
        internal static IEnumerable<RectInt> Rects(string tool, int W, int H, IList<SVCRetouch> items, int k) =>
            (items ?? Array.Empty<SVCRetouch>()).Where(r => r.tool == tool && (r.variant < 0 || r.variant == k) && Check(r, W, H) == null)
            .Select(r => new RectInt((int)r.x, (int)r.y, Math.Min(r.w, W - (int)r.x), Math.Min(r.h, H - (int)r.y)));

        static float Dist(Vector4 a, Vector4 b) => (a - b).magnitude * 0.57735f;

        /// <summary>
        /// 範囲の画素を、範囲の外の色で埋める: 8 つの向きそれぞれで両側の外の画素を見て、色が近い (線・面がつながる) 向きほど重く混ぜる。
        /// 輪郭の上の汚れは、輪郭に沿った向きの色で埋まる。
        /// </summary>
        static void Erase(Vector4[] f, int W, int H, RectInt a, SVCRetouch r)
        {
            var src = f; // 読むのは範囲の外と、書く前のその画素だけ
            bool Out(int x, int y) => x < a.xMin || y < a.yMin || x >= a.xMax || y >= a.yMax;
            bool In(int x, int y) => x >= 0 && y >= 0 && x < W && y < H;
            for (int y = a.yMin; y < a.yMax; y++)
                for (int x = a.xMin; x < a.xMax; x++)
                {
                    Vector4 sum = Vector4.zero;
                    float ws = 0;
                    for (int d = 0; d < 8; d++)
                    {
                        float th = d * Mathf.PI / 8, dx = Mathf.Cos(th), dy = Mathf.Sin(th), s = 1 / Math.Max(Math.Abs(dx), Math.Abs(dy));
                        dx *= s;
                        dy *= s;
                        // 片側へ、範囲の外に出るまで進む
                        bool March(int sg, out Vector4 c, out Vector4 c2, out float dist)
                        {
                            int i = 1, px, py;
                            while (true)
                            {
                                px = x + Mathf.RoundToInt(sg * i * dx);
                                py = y + Mathf.RoundToInt(sg * i * dy);
                                if (Out(px, py)) break;
                                i++;
                            }

                            dist = i * s;
                            c = c2 = Vector4.zero;
                            if (!In(px, py)) return false;
                            c = c2 = src[py * W + px];
                            int qx = x + Mathf.RoundToInt(sg * (i + 1) * dx), qy = y + Mathf.RoundToInt(sg * (i + 1) * dy);
                            if (In(qx, qy)) c2 = src[qy * W + qx];
                            return true;
                        }

                        bool ga = March(1, out var ca, out var ca2, out float da), gb = March(-1, out var cb, out var cb2, out float db);
                        if (!ga && !gb) continue;
                        float cost = ga && gb ? Dist(ca, cb) + 0.5f * (Dist(ca, ca2) + Dist(cb, cb2)) : 0.5f;
                        var v = !ga ? cb : !gb ? ca : (ca * db + cb * da) / (da + db);
                        float w = Mathf.Pow(cost + 0.01f, -3) / (da + db);
                        sum += v * w;
                        ws += w;
                    }

                    if (ws <= 0) continue;
                    sum /= ws;
                    int q = y * W + x;
                    if (r.tolerance > 0 && Dist(sum, src[q]) < r.tolerance) continue;
                    f[q] = Vector4.Lerp(src[q], sum, r.strength);
                }
        }

        /// <summary>色の差が tolerance 以内の画素どうしを混ぜて、ディザ・ざらつきを均す (輪郭は越えない)。まわり 3 × 3 の中央の色を基準にするので、1 画素の点も消える。</summary>
        static void Flatten(Vector4[] f, int W, int H, RectInt a, SVCRetouch r)
        {
            const int R = 4;
            float tol = r.tolerance > 0 ? r.tolerance : 0.06f;
            var org = (Vector4[])f.Clone();
            for (int pass = 0; pass < 2; pass++)
            {
                var src = (Vector4[])f.Clone();
                System.Threading.Tasks.Parallel.For(a.yMin, a.yMax, y =>
                {
                    var n = new float[9];
                    for (int x = a.xMin; x < a.xMax; x++)
                    {
                        Vector4 mid = default;
                        for (int c = 0; c < 4; c++)
                        {
                            for (int i = 0; i < 9; i++) n[i] = src[Mathf.Clamp(y + i / 3 - 1, 0, H - 1) * W + Mathf.Clamp(x + i % 3 - 1, 0, W - 1)][c];
                            Array.Sort(n);
                            mid[c] = n[4];
                        }

                        Vector4 sum = Vector4.zero;
                        float ws = 0;
                        for (int v = Math.Max(0, y - R); v <= Math.Min(H - 1, y + R); v++)
                            for (int u = Math.Max(0, x - R); u <= Math.Min(W - 1, x + R); u++)
                            {
                                var c = src[v * W + u];
                                float d = Dist(c, mid) / tol, w = Mathf.Exp(-0.5f * d * d - ((u - x) * (u - x) + (v - y) * (v - y)) / 4.5f);
                                sum += c * w;
                                ws += w;
                            }

                        if (ws > 1e-3f) f[y * W + x] = Vector4.Lerp(src[y * W + x], sum / ws, pass == 0 ? 1 : 0.5f);
                    }
                });
            }

            for (int y = a.yMin; y < a.yMax; y++)
                for (int x = a.xMin; x < a.xMax; x++) f[y * W + x] = Vector4.Lerp(org[y * W + x], f[y * W + x], r.strength);
        }

        /// <summary>線・輪郭の向きを求め、向きに沿ってならす (自動の線ならし EdgeSmooth と同じ計算を、模様かどうかを見分けずに強くかける)。</summary>
        static void Smooth(Vector4[] f, int W, int H, RectInt a, SVCRetouch r)
        {
            const int M = 16;
            int x0 = Math.Max(0, a.xMin - M), y0 = Math.Max(0, a.yMin - M), cw = Math.Min(W, a.xMax + M) - x0, ch = Math.Min(H, a.yMax + M) - y0;
            var g = new float[cw * ch * 4];
            for (int y = 0; y < ch; y++)
                for (int x = 0; x < cw; x++)
                    for (int c = 0; c < 4; c++) g[(y * cw + x) * 4 + c] = f[(y0 + y) * W + x0 + x][c];
            var o = EdgeSmooth.Apply(g, cw, ch, out _, out _, force: Mathf.Clamp01(r.strength));
            for (int y = a.yMin; y < a.yMax; y++)
                for (int x = a.xMin; x < a.xMax; x++)
                {
                    int i = ((y - y0) * cw + x - x0) * 4;
                    f[y * W + x] = new Vector4(o[i], o[i + 1], o[i + 2], o[i + 3]);
                }
        }

        /// <summary>始点から終点への線に沿ってならす: 線と平行な向きのガウス平均に置き換える (点線・階段が、まっすぐな線になる)。</summary>
        static void Line(Vector4[] f, int W, int H, SVCRetouch r)
        {
            const float Sigma = 3;
            var src = (Vector4[])f.Clone();
            // 画素の中心どうしを結ぶ
            Vector2 a = new Vector2(r.x, r.y), b = new Vector2(r.x2, r.y2), dir = (b - a).normalized;
            float len = (b - a).magnitude, half = Math.Max(0.5f, r.width * 0.5f);
            Vector4 At(float x, float y)
            {
                int xa = Mathf.FloorToInt(x), ya = Mathf.FloorToInt(y);
                Span<float> cx = stackalloc float[4], cy = stackalloc float[4];
                EdgeSmooth.CatmullRom(x - xa, cx);
                EdgeSmooth.CatmullRom(y - ya, cy);
                Vector4 s = Vector4.zero;
                for (int j = 0; j < 4; j++)
                    for (int i = 0; i < 4; i++) s += src[Mathf.Clamp(ya + j - 1, 0, H - 1) * W + Mathf.Clamp(xa + i - 1, 0, W - 1)] * (cx[i] * cy[j]);
                return s;
            }

            int m = Mathf.CeilToInt(half) + 1;
            for (int y = Math.Max(0, (int)Math.Min(a.y, b.y) - m); y <= Math.Min(H - 1, (int)Math.Max(a.y, b.y) + m); y++)
                for (int x = Math.Max(0, (int)Math.Min(a.x, b.x) - m); x <= Math.Min(W - 1, (int)Math.Max(a.x, b.x) + m); x++)
                {
                    var p = new Vector2(x, y) - a;
                    float u = Vector2.Dot(p, dir), v = Math.Abs(p.x * dir.y - p.y * dir.x), w = Mathf.Clamp01(half + 0.5f - v) * Mathf.Clamp01(r.strength);
                    if (w <= 0 || u < -0.5f || u > len + 0.5f) continue;
                    Vector4 sum = Vector4.zero;
                    float ws = 0;
                    for (float t = -3 * Sigma; t <= 3 * Sigma; t += 0.5f)
                    {
                        if (u + t < -0.5f || u + t > len + 0.5f) continue;
                        float g = Mathf.Exp(-t * t / (2 * Sigma * Sigma));
                        sum += At(x + t * dir.x, y + t * dir.y) * g;
                        ws += g;
                    }

                    if (ws <= 0) continue;
                    var o = Vector4.Lerp(src[y * W + x], sum / ws, w);
                    o.w = Mathf.Clamp01(o.w);
                    for (int c = 0; c < 3; c++) o[c] = Mathf.Clamp(o[c], 0, o.w);
                    f[y * W + x] = o;
                }
        }

        /// <summary>まわり 11 × 11 の中央の色 (背景) との差を、最大 2 倍に広げる。細い線・点は中央の色に入らないので、背景は変わらない。</summary>
        static void Emphasize(Vector4[] f, int W, int H, RectInt a, SVCRetouch r)
        {
            const int R = 5;
            var src = (Vector4[])f.Clone();
            System.Threading.Tasks.Parallel.For(a.yMin, a.yMax, y =>
            {
                var n = new float[(2 * R + 1) * (2 * R + 1)];
                for (int x = a.xMin; x < a.xMax; x++)
                {
                    Vector4 mid = default, p = src[y * W + x];
                    for (int c = 0; c < 4; c++)
                    {
                        int m = 0;
                        for (int v = Math.Max(0, y - R); v <= Math.Min(H - 1, y + R); v++)
                            for (int u = Math.Max(0, x - R); u <= Math.Min(W - 1, x + R); u++) n[m++] = src[v * W + u][c];
                        Array.Sort(n, 0, m);
                        mid[c] = n[m / 2];
                    }

                    // ざらつき (小さな差) は強めない
                    float gain = Mathf.Clamp01(r.strength) * Mathf.Clamp01((Dist(p, mid) - 0.02f) / 0.04f);
                    if (gain <= 0) continue;
                    var o = p + (p - mid) * gain;
                    o.w = Mathf.Clamp01(o.w);
                    for (int c = 0; c < 3; c++) o[c] = Mathf.Clamp(o[c], 0, o.w);
                    f[y * W + x] = o;
                }
            });
        }

        static void Copy(Vector4[] f, int W, int H, RectInt a, SVCRetouch r)
        {
            var src = r.tool == "clone" ? (Vector4[])f.Clone() : null;
            Vector4 one = default;
            if (src == null)
            {
                bool html = ColorUtility.TryParseHtmlString(r.color, out var c);
                one = html ? new Vector4(c.r * c.a, c.g * c.a, c.b * c.a, c.a) : f[r.sy * W + r.sx];
            }

            for (int y = a.yMin; y < a.yMax; y++)
                for (int x = a.xMin; x < a.xMax; x++)
                    f[y * W + x] = Vector4.Lerp(f[y * W + x], src != null ? src[(y - a.yMin + r.sy) * W + x - a.xMin + r.sx] : one, r.strength);
        }
    }
}
