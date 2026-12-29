using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 元画像と描画結果の差が大きい所を見つけ、「どう違うか」と「そこがどう記録されているか」から、効きそうな設定を選ぶ。
    /// 差は、画質の計測と同じ FLIP (見て気づく差。0〜1)。画面は DiffTour。
    /// </summary>
    internal static class DiffSpots
    {
        /// <summary>どう違うか。</summary>
        internal enum Look
        {
            Color,  // 広く色がずれた
            Lost,   // 細かい模様・線が薄くなった
            Noise,  // 元に無い点・ざらつきが付いた
            Shape,  // 線や形の位置・形が違う
        }

        /// <summary>そこの記録のしかた (一番広い面積のもの)。</summary>
        internal enum Place
        {
            Plain,
            Shrunk,
            Magnified,
            Reused,
            Own,
        }

        internal sealed class Spot
        {
            public int variant;
            /// <summary>同じ所が同じくらい違う、ほかの色違い。</summary>
            public List<int> also = new List<int>();
            /// <summary>元画像の座標 (左上が原点)。</summary>
            public RectInt rect;
            /// <summary>範囲の差 (FLIP の平均)。</summary>
            public float diff;
            /// <summary>並べる順。差の大きさに、広さを少し足したもの。</summary>
            public float score;
            public Look look;
            public Place place;
            /// <summary>元画像がなめらかな所か (グラデーション・単色)。</summary>
            public bool smooth;
            /// <summary>もう色違い特有のブロックで描いている (範囲の半分より広い)。</summary>
            public bool own;
        }

        const int OwnMark = 0x80; // Places の、色違い特有のブロックの印
        internal const int Cell = 8, MaxSpots = 20, MaxPerVariant = 12;
        /// <summary>1 か所の広さの上限 (最も違うマスからのマスの数)。</summary>
        const int Reach = 5;
        /// <summary>これより小さい差は、どんなにきれいな絵でも挙げない。</summary>
        const float MinDiff = 0.06f;

        /// <summary>差の大きい所を、大きい順に。描けないセット (追加の色違いなど) は呼び出し側で除く。</summary>
        internal static List<Spot> Find(SvcSetData data, IList<Texture2D> rendered)
        {
            var all = new List<Spot>();
            for (int k = 0; k < data.VariantCount && k < rendered.Count; k++)
            {
                var raw = RetouchView.Source(data, k);
                if (!Comparable(raw, rendered[k])) continue;
                all.AddRange(InVariant(data, k, raw.GetPixels32(), rendered[k].GetPixels32(), raw.width, raw.height));
            }

            return Merge(all.OrderByDescending(s => s.score)).Take(MaxSpots).ToList();
        }

        internal static bool Comparable(Texture2D raw, Texture2D drawn) =>
            raw != null && drawn != null && raw.isReadable && raw.width == drawn.width && raw.height == drawn.height;

        /// <summary>同じ所の、ほかの色違いの分をまとめる (一番違うものを残す)。</summary>
        static List<Spot> Merge(IEnumerable<Spot> sorted)
        {
            var kept = new List<Spot>();
            foreach (var s in sorted)
            {
                var same = kept.FirstOrDefault(t => t.variant != s.variant && t.look == s.look && !t.also.Contains(s.variant) && Overlap(t.rect, s.rect) > 0.5f);
                if (same != null) same.also.Add(s.variant);
                else kept.Add(s);
            }

            return kept;
        }

        /// <summary>重なりの面積 ÷ 小さい方の面積。</summary>
        internal static float Overlap(RectInt a, RectInt b)
        {
            long w = Math.Min(a.xMax, b.xMax) - Math.Max(a.x, b.x), h = Math.Min(a.yMax, b.yMax) - Math.Max(a.y, b.y);
            return w <= 0 || h <= 0 ? 0 : w * h / (float)Math.Min((long)a.width * a.height, (long)b.width * b.height);
        }

        /// <summary>範囲の差 (FLIP の平均)。ビルドの前後で、直ったかを比べる用。</summary>
        internal static float Measure(SvcSetData data, int k, Texture2D drawn, RectInt rect)
        {
            var raw = k < data.VariantCount ? RetouchView.Source(data, k) : null;
            if (!Comparable(raw, drawn)) return float.NaN;
            int W = raw.width, H = raw.height;
            // FLIP はまわりも見るので、余裕を付けて切り取る
            const int M = 16;
            int x0 = Mathf.Max(0, rect.x - M), y0 = Mathf.Max(0, rect.y - M), w = Mathf.Min(W, rect.xMax + M) - x0, h = Mathf.Min(H, rect.yMax + M) - y0;
            if (w <= 0 || h <= 0) return float.NaN;
            Color32[] Cut(Color32[] px)
            {
                var o = new Color32[w * h];
                for (int y = 0; y < h; y++) Array.Copy(px, (H - 1 - y0 - y) * W + x0, o, (h - 1 - y) * w, w);
                return o;
            }

            var flip = Flip.Map(Downscaler.Premul(Cut(raw.GetPixels32())), Downscaler.Premul(Cut(drawn.GetPixels32())), w, h);
            double sum = 0;
            int n = 0;
            for (int y = rect.y; y < Math.Min(H, rect.yMax); y++)
                for (int x = rect.x; x < Math.Min(W, rect.xMax); x++, n++)
                    sum += flip[(h - 1 - (y - y0)) * w + x - x0];
            return n == 0 ? float.NaN : (float)(sum / n);
        }

        static List<Spot> InVariant(SvcSetData data, int k, Color32[] src, Color32[] res, int W, int H)
        {
            float[] o = Downscaler.Premul(src), d = Downscaler.Premul(res);
            var flip = Flip.Map(o, d, W, H);
            // 8 画素のマスごとの平均 (下から)。透明なマスは数えない
            int cw = (W + Cell - 1) / Cell, ch = (H + Cell - 1) / Cell;
            var cell = new float[cw * ch];
            double sum = 0, sum2 = 0;
            int used = 0;
            for (int cy = 0; cy < ch; cy++)
                for (int cx = 0; cx < cw; cx++)
                {
                    int x1 = Math.Min(W, (cx + 1) * Cell), y1 = Math.Min(H, (cy + 1) * Cell), n = 0;
                    float s = 0, a = 0;
                    for (int y = cy * Cell; y < y1; y++)
                        for (int x = cx * Cell; x < x1; x++, n++)
                        {
                            s += flip[y * W + x];
                            a += o[(y * W + x) * 4 + 3] + d[(y * W + x) * 4 + 3];
                        }

                    if (a <= 0) continue;
                    float v = s / n;
                    cell[cy * cw + cx] = v;
                    sum += v;
                    sum2 += v * v;
                    used++;
                }

            var list = new List<Spot>();
            if (used == 0) return list;
            // 絵全体の差の大きさに対して、とくに大きい所だけを挙げる
            double mean = sum / used;
            float limit = Mathf.Max(MinDiff, (float)(mean + 1.5 * Math.Sqrt(Math.Max(0, sum2 / used - mean * mean))));
            var taken = new bool[cell.Length];
            var labels = Places(data, k, W, H);
            foreach (int c in Enumerable.Range(0, cell.Length).Where(i => cell[i] > limit).OrderByDescending(i => cell[i]))
            {
                if (list.Count >= MaxPerVariant) break;
                if (taken[c]) continue;
                // 最も違うマスから、つながっている違うマスを集める
                int px = c % cw, py = c / cw, minX = px, maxX = px, minY = py, maxY = py, count = 0;
                float total = 0;
                var next = new Queue<int>();
                next.Enqueue(c);
                taken[c] = true;
                while (next.Count > 0)
                {
                    int i = next.Dequeue(), x = i % cw, y = i / cw;
                    total += cell[i];
                    count++;
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y);
                    maxY = Math.Max(maxY, y);
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (nx < 0 || ny < 0 || nx >= cw || ny >= ch || Math.Abs(nx - px) > Reach || Math.Abs(ny - py) > Reach) continue;
                            int j = ny * cw + nx;
                            if (taken[j] || cell[j] <= limit * 0.8f) continue;
                            taken[j] = true;
                            next.Enqueue(j);
                        }
                }

                // すぐ隣を、別の 1 か所として挙げない
                for (int y = Math.Max(0, minY - 1); y <= Math.Min(ch - 1, maxY + 1); y++)
                    for (int x = Math.Max(0, minX - 1); x <= Math.Min(cw - 1, maxX + 1); x++)
                        taken[y * cw + x] = true;

                int bx = minX * Cell, by = minY * Cell, bw = Math.Min(W, (maxX + 1) * Cell) - bx, bh = Math.Min(H, (maxY + 1) * Cell) - by;
                var spot = new Spot { variant = k, rect = new RectInt(bx, H - by - bh, bw, bh), diff = total / count, score = total / count * (1 + 0.15f * Mathf.Log(count, 2)) };
                Judge(spot, o, d, labels, W, bx, by, bw, bh);
                list.Add(spot);
            }

            return list;
        }

        /// <summary>画素ごとの記録のしかた (下から。区間の無い所は Plain)。</summary>
        static byte[] Places(SvcSetData data, int k, int W, int H)
        {
            var res = new byte[W * H];
            var rects = data.diceRects;
            if (rects == null) return res;
            const int S = SpriteVariantBuilder.DiceLayout.Stride;
            var r = data.report;
            float sx = W / (float)Math.Max(1, r.sourceWidth), sy = H / (float)Math.Max(1, r.sourceHeight); // 縮小して作った絵 → 元画像
            bool offset = r.alignOffsets != null && r.alignOffsets.Length >= k * 2 + 2;
            int ox = offset ? r.alignOffsets[k * 2] : 0, oy = offset ? r.alignOffsets[k * 2 + 1] : 0;
            for (int i = 0; i < rects.Length / S; i++)
            {
                long mask = data.diceMasks != null && i < data.diceMasks.Length ? data.diceMasks[i] : 0;
                if (mask != 0 && (mask >> k & 1) == 0) continue;
                int o = i * S, w = rects[o + 2], h = rects[o + 3], t = rects[o + 6];
                if (w <= 0 || h <= 0) continue;
                long ta = (long)SpriteVariantBuilder.DiceLayout.TexW(t, w) * SpriteVariantBuilder.DiceLayout.TexH(t, h), wa = (long)w * h;
                var p = ta < wa ? Place.Shrunk : (t & SpriteVariantBuilder.DiceLayout.ReuseFlag) != 0 ? Place.Reused : ta > wa ? Place.Magnified : data.IsOwnBlock(i) ? Place.Own : Place.Plain;
                bool only = data.IsVariantOnly(i);
                if (p == Place.Plain && !only) continue;
                var v = data.VisibleRect(i);
                int x0 = Mathf.Clamp(Mathf.RoundToInt((v.x + r.indexRect.x - ox) * sx), 0, W), x1 = Mathf.Clamp(Mathf.RoundToInt((v.xMax + r.indexRect.x - ox) * sx), 0, W);
                int y0 = Mathf.Clamp(Mathf.RoundToInt((v.y + r.indexRect.y - oy) * sy), 0, H), y1 = Mathf.Clamp(Mathf.RoundToInt((v.yMax + r.indexRect.y - oy) * sy), 0, H);
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                        res[y * W + x] = (byte)((byte)p | (only ? OwnMark : 0));
            }

            return res;
        }

        /// <summary>どう違うかと、記録のしかたを決める。x・y は左下から。</summary>
        static void Judge(Spot s, float[] o, float[] d, byte[] places, int W, int x0, int y0, int w, int h)
        {
            int n = w * h;
            var votes = new int[5];
            int own = 0;
            float[] A = new float[n * 3], B = new float[n * 3];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x, p = (y0 + y) * W + x0 + x;
                    votes[places[p] & ~OwnMark]++;
                    if ((places[p] & OwnMark) != 0) own++;
                    // 灰色の背景に重ねる
                    float ga = 0.5f * (1 - o[p * 4 + 3]), gb = 0.5f * (1 - d[p * 4 + 3]);
                    ToLab(o[p * 4] + ga, o[p * 4 + 1] + ga, o[p * 4 + 2] + ga, A, i * 3);
                    ToLab(d[p * 4] + gb, d[p * 4 + 1] + gb, d[p * 4 + 2] + gb, B, i * 3);
                }

            s.place = (Place)Array.IndexOf(votes, votes.Max());
            s.own = own * 2 > n;
            // 8 画素ごとの平均どうしの差 (色のずれ) と、画素ごとの差の平均
            double wide = 0, fine = 0, ea = 0, eb = 0;
            int cells = 0;
            for (int cy = 0; cy < h; cy += Cell)
                for (int cx = 0; cx < w; cx += Cell)
                {
                    double l = 0, a = 0, b = 0;
                    int m = 0;
                    for (int y = cy; y < Math.Min(h, cy + Cell); y++)
                        for (int x = cx; x < Math.Min(w, cx + Cell); x++, m++)
                        {
                            int i = (y * w + x) * 3;
                            float dl = B[i] - A[i], da = B[i + 1] - A[i + 1], db = B[i + 2] - A[i + 2];
                            l += dl;
                            a += da;
                            b += db;
                            fine += Math.Sqrt(dl * dl + da * da + db * db);
                        }

                    wide += Math.Sqrt(l * l + a * a + b * b) / m;
                    cells++;
                }

            wide /= cells;
            fine /= n;
            // となりの画素との明るさの差 (細かさ)
            int pairs = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 3;
                    if (x + 1 < w)
                    {
                        ea += Math.Abs(A[i + 3] - A[i]);
                        eb += Math.Abs(B[i + 3] - B[i]);
                        pairs++;
                    }

                    if (y + 1 >= h) continue;
                    ea += Math.Abs(A[i + w * 3] - A[i]);
                    eb += Math.Abs(B[i + w * 3] - B[i]);
                    pairs++;
                }

            ea /= Math.Max(1, pairs);
            eb /= Math.Max(1, pairs);
            s.smooth = ea < 1.2;
            s.look = wide > fine * 0.6 ? Look.Color : eb < ea * 0.75 ? Look.Lost : eb > ea * 1.2 + 0.2 ? Look.Noise : Look.Shape;
        }

        static void ToLab(float r, float g, float b, float[] o, int i)
        {
            float L(float c) => c <= 0.04045f ? Math.Max(0, c) / 12.92f : (float)Math.Pow((c + 0.055f) / 1.055f, 2.4f);
            float F(float t) => t > 0.008856f ? (float)Math.Pow(t, 1 / 3.0) : 7.787f * t + 16f / 116f;
            r = L(r);
            g = L(g);
            b = L(b);
            float x = F((0.4124f * r + 0.3576f * g + 0.1805f * b) / 0.9505f), y = F(0.2126f * r + 0.7152f * g + 0.0722f * b), z = F((0.0193f * r + 0.1192f * g + 0.9505f * b) / 1.089f);
            o[i] = 116 * y - 16;
            o[i + 1] = 500 * (x - y);
            o[i + 2] = 200 * (y - z);
        }

        // ------------------------------------------------------------------ 説明と、効きそうな設定

        internal static string LookText(Spot s) => s.look switch
        {
            Look.Color => s.smooth ? SVCLoc.T("なめらかな箇所の色がずれています", "Colors are off in a smooth area") : SVCLoc.T("色がずれています", "Colors are off"),
            Look.Lost => SVCLoc.T("細かい模様や線が薄くなっています", "Fine patterns or lines got weaker"),
            Look.Noise => SVCLoc.T("元画像に無い点・ざらつきが付いています", "Dots or roughness that aren't in the original appeared"),
            _ => SVCLoc.T("線や形が、元画像と違っています", "Lines or shapes differ from the original"),
        };

        internal static string PlaceText(Spot s, SvcSetData data) => s.place switch
        {
            Place.Reused when s.own => SVCLoc.T("ほかの箇所と同じ絵を使い回している、色違い特有のブロックです", "A variant-only block that reuses the same picture as elsewhere"),
            Place.Shrunk => SVCLoc.T("縮小して記録した箇所です", "Stored shrunk"),
            Place.Magnified => SVCLoc.T("拡大して記録した箇所です", "Stored magnified"),
            Place.Reused => SVCLoc.T("別の箇所のブロックを使い回している箇所です", "Reuses a block from elsewhere"),
            Place.Own => SVCLoc.T("色違い特有のブロックです", "A variant-only block"),
            _ => data.IsShared && s.variant != data.sharedBase
                ? SVCLoc.T("基準の絵にカラーシフト区画を重ねて描いている箇所です", "Drawn from the base image through the color shift grid")
                : SVCLoc.T("そのままの大きさで記録した箇所です", "Stored at its normal size"),
        };

        /// <summary>この違いに効きそうな項目を、効きやすい順に。その画像・設定で使えない項目は、画面の側で除く。</summary>
        internal static void Fixes(Spot s, SvcSetData data, SVCHelp.List l)
        {
            var c = l.s;
            bool grid = data.IsShared && s.variant != data.sharedBase && !s.own;
            // まず、その所の記録のしかたに直接効くもの
            if (s.place == Place.Shrunk)
            {
                if (s.smooth) l.Down(nameof(c.shrinkMaxInfo), 1f, 1f);
                l.Down(nameof(c.shrinkDeltaE), 0.5f, 0.5f);
            }

            if (s.place == Place.Reused)
            {
                l.Down(nameof(c.shareDeltaE), 1f, 1f);
                l.Down(nameof(c.noiseTolerance), 0.25f, 0f);
                l.Up(nameof(c.originalFidelity), 25, 100);
                l.Off(nameof(c.mirrorFlipExceptDiff));
                l.Down(nameof(c.mirrorDeltaE), 4f, 0f);
            }

            if (grid)
            {
                l.Down(nameof(c.sharedTolerance), 2, 1);
                l.Down(nameof(c.sharedMiddle), 40, 0);
                l.Spacing(true);
            }

            if (c.downscale < 1f && s.look != Look.Color) l.Up(nameof(c.downscale), 0.25f, 1f);
            bool some = !data.IsShared && !data.plain && s.also.Count + 1 < data.VariantCount; // 一部の色違いだけ
            switch (s.look)
            {
                case Look.Color:
                    if (data.IsShared || data.plain) break;
                    if (s.smooth)
                    {
                        l.Off(nameof(c.snapPaletteCoords));
                        l.Down(nameof(c.uniformBlockDeltaE), 0.5f, 0f);
                    }

                    l.Palette(true);
                    l.FinerPaletteFormat();
                    if (some) l.Down(nameof(c.sameSpotDeltaE), 2f, 1f);
                    l.Up(nameof(c.paletteRefinePasses), 1, 2);
                    if (c.optimizeEnabled) l.Down(nameof(c.optimizeSmoothDeltaE), 2f, 0f);
                    break;
                case Look.Lost:
                    l.On(nameof(c.magnifyComplexAreas));
                    if (c.magnifyComplexAreas) l.Down(nameof(c.magnifyLambda), Mathf.Max(0.01f, c.magnifyLambda * 0.5f), 0.01f);
                    if (c.optimizeEnabled)
                    {
                        l.Down(nameof(c.optimizeSmoothDeltaE), 2f, 0f);
                        l.Down(nameof(c.optimizeRedrawPixels), 3, 0);
                    }

                    if (c.magnifyComplexAreas) l.Up(nameof(c.magnifyPattern), 25, 100);
                    if (some) l.Down(nameof(c.differenceThreshold), 0.1f, 0.1f);
                    break;
                case Look.Noise:
                    l.On(nameof(c.magnifyComplexAreas));
                    if (c.magnifyComplexAreas) l.Down(nameof(c.magnifyLambda), Mathf.Max(0.01f, c.magnifyLambda * 0.5f), 0.01f);
                    l.Down(nameof(c.rdoDeltaE), 0.5f, 0f);
                    if (!data.IsShared && !data.plain)
                    {
                        l.FinerPaletteFormat();
                        l.Up(nameof(c.paletteRefinePasses), 1, 2);
                    }

                    break;
                default:
                    if (some)
                    {
                        l.On(nameof(c.alignVariants));
                        l.Down(nameof(c.differenceThreshold), 0.1f, 0.1f);
                        l.Down(nameof(c.sameSpotDeltaE), 2f, 1f);
                    }

                    l.On(nameof(c.magnifyComplexAreas));
                    if (c.magnifyComplexAreas) l.Down(nameof(c.magnifyLambda), Mathf.Max(0.01f, c.magnifyLambda * 0.5f), 0.01f);
                    if (c.optimizeEnabled) l.Down(nameof(c.optimizeRedrawPixels), 3, 0);
                    l.Down(nameof(c.rdoDeltaE), 0.5f, 0f);
                    break;
            }

            // 最後に、どの違いにも効くが、容量の増え方が大きいもの
            l.Index(true, 4);
        }
    }
}
