using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    // カラーパレットの色違い特有のブロックの使い回し: 違う所を一続きの絵ごとに切り出し、同じ絵は 1 つだけ記録して、ほかの色違い・ほかの位置・反転した向きでも指す。
    // 切り出した絵は共通のブロックの上に重ねて描く。その下になる共通のブロックは、ほかの色違いの絵で埋めておくので、共有・縮小しやすくなる。
    public static partial class SpriteVariantBuilder
    {
        const float PaletteUnitGain = 0.9f;   // 使い回すと、格子の色違い特有のブロックよりこの割合まで小さくなるときに使う
        const float PaletteUnitSure = 0.5f;   // 切り出した絵の面積が、描く所の面積のこの割合以下なら、違う所を詳しく調べずに使う
        const int PaletteUnitPixels = 16;     // 違う画素がこれより少ない所は切り出さない (格子のブロックと同じ)
        const int PaletteUnitCell = 22;       // 大きい絵を切る大きさ (画素)。見積もりの格子にも使う

        internal sealed class PaletteUnits
        {
            public List<(int k, RectInt r)> slots;
            public List<OwnPlace> places;
            /// <summary>切り出した絵のもと (色違いごと)。drawn は waifu2x に合わせたあとのもの。</summary>
            public Color32[][] pics, drawn;
            /// <summary>色違いごとの、切り出した絵が覆う画素。</summary>
            public bool[][] cover;
            /// <summary>絵ごとの拡大記録の倍率 (2 回目に決める)。null = すべて等倍。</summary>
            public float[] scale;
            /// <summary>切り出さなかった所の、違う画素 (格子の色違い特有のブロックで記録する)。</summary>
            public bool[][] rest;
            public float[][] restResidual;
            public Color32[][] fill;
            /// <summary>色違いごとの、切り出さなかった範囲。</summary>
            public List<RectInt>[] left;
            public int w, h;

            /// <summary>切り出した絵を重ねた、色違いごとの絵。</summary>
            public Color32[][] Composite(Color32[][] work) => work.Select((p, k) =>
            {
                var c = (Color32[])p.Clone();
                for (int i = 0; i < c.Length; i++) if (cover[k][i]) c[i] = pics[k][i];
                return c;
            }).ToArray();

            /// <summary>覆われる画素を from の色に戻した絵。</summary>
            public Color32[][] Covered(Color32[][] work, Color32[][] from) => work.Select((p, k) =>
            {
                var c = (Color32[])p.Clone();
                for (int i = 0; i < c.Length; i++) if (cover[k][i]) c[i] = from[k][i];
                return c;
            }).ToArray();
        }

        /// <summary>
        /// 切り出す絵を決める。variantDiff = null なら、大部分が同じ絵の組で、切り出した絵の半分以上を使い回せるときだけ決める。
        /// 使い回せる絵が無い・小さくならないなら null (今までどおり格子のブロックにする)。
        /// </summary>
        static PaletteUnits FindPaletteUnits(Color32[][] src, int W, int H, bool[][] variantDiff, float[][] residual, SpriteVariantBuildSettings settings, System.Text.StringBuilder log)
        {
            int K = src.Length, N = W * H, B = PaletteUnitCell, fb = SVCFormats.Block(settings.indexBlock);
            var asked = new bool[K][];
            foreach (var e in settings.ownEdits ?? new List<SVCBlockEdit>())
            {
                if (e.kind != SVCEditKind.VariantOwn || !e.on || e.variant < 0 || e.variant >= K) continue;
                var m = asked[e.variant] ??= new bool[N];
                for (int y = e.y; y < Math.Min(H, e.y + e.h); y++)
                    for (int x = e.x; x < Math.Min(W, e.x + e.w); x++) m[y * W + x] = true;
            }

            var common = CommonPicture(src, W, H, out float agree, true);
            if (variantDiff == null && common == null) return null;
            // 格子の色違い特有のブロックで記録したときの、容量の目安
            int gridCells = 0;
            for (int k = 0; k < K && variantDiff != null; k++)
                for (int y0 = 0; y0 < H; y0 += B)
                    for (int x0 = 0; x0 < W; x0 += B)
                    {
                        int n = 0;
                        float worst = 0;
                        for (int y = y0; y < Math.Min(H, y0 + B); y++)
                            for (int x = x0; x < Math.Min(W, x0 + B); x++)
                            {
                                int i = y * W + x;
                                if (!variantDiff[k][i] && (asked[k] == null || !asked[k][i])) continue;
                                n++;
                                worst = Math.Max(worst, asked[k] != null && asked[k][i] ? float.MaxValue : residual[k][i]);
                            }

                        if (n >= PaletteUnitPixels && worst > settings.sameSpotDeltaE) gridCells++;
                    }

            double grid = gridCells * (16.0 * Math.Pow((B + 2 + fb - 1) / fb, 2) + SpriteQuadBytes / 3.0);
            PaletteUnits best = null;
            double bestBytes = double.MaxValue;
            string note = null;
            if (common != null) Try(true);
            if (gridCells > 0) Try(false);
            if (best == null) return null;
            double Area(IEnumerable<RectInt> l) => l.Sum(r => (double)r.width * r.height);
            bool use = variantDiff != null ? bestBytes < grid * PaletteUnitGain : Area(best.slots.Select(s => s.r)) <= PaletteUnitSure * best.places.Sum(p => (double)p.rect.width * p.rect.height * BitCount(p.mask));
            log.AppendLine($"  repeated pictures: {note}, about {bestBytes / 1024:F0} KB {(variantDiff == null ? "" : $" (grid blocks {gridCells}, {grid / 1024:F0} KB)")}{(use ? "" : ", not used")}");
            return use ? best : null;

            void Try(bool useCommon)
            {
                var fill = new Color32[K][];
                var diff = new bool[K][];
                Parallel.For(0, K, k =>
                {
                    var d = diff[k] = new bool[N];
                    var f = fill[k] = new Color32[N];
                    // ほかの色違いの絵を、色の近い順に
                    int[] near = null;
                    if (!useCommon)
                    {
                        var dist = new double[K];
                        for (int j = 0; j < K; j++)
                            for (int i = 0; i < N; i += 7)
                                if (!variantDiff[k][i] && !variantDiff[j][i])
                                    dist[j] += Math.Abs(src[k][i].r - src[j][i].r) + Math.Abs(src[k][i].g - src[j][i].g) + Math.Abs(src[k][i].b - src[j][i].b) + Math.Abs(src[k][i].a - src[j][i].a);
                        near = Enumerable.Range(0, K).Where(j => j != k).OrderBy(j => dist[j]).ToArray();
                    }

                    for (int i = 0; i < N; i++)
                    {
                        bool ask = asked[k] != null && asked[k][i];
                        if (useCommon)
                        {
                            Color32 a = src[k][i], b = common[i];
                            float aa = a.a / 255f, ba = b.a / 255f;
                            d[i] = ask || Math.Abs(aa - ba) > UnitDiff || Math.Max(Math.Abs(a.r * aa - b.r * ba), Math.Max(Math.Abs(a.g * aa - b.g * ba), Math.Abs(a.b * aa - b.b * ba))) > UnitDiff * 255;
                            f[i] = b;
                            continue;
                        }

                        d[i] = ask || variantDiff[k][i];
                        f[i] = src[near[0]][i];
                        foreach (int j in near)
                            if (!variantDiff[j][i] && (asked[j] == null || !asked[j][i]))
                            {
                                f[i] = src[j][i];
                                break;
                            }
                    }
                });

                // 重ねて描けるのは、切り出す絵が不透明か、下に何も無い所だけ
                bool Clear(int k, RectInt r)
                {
                    for (int y = r.yMin; y < r.yMax; y++)
                        for (int x = r.xMin; x < r.xMax; x++)
                            if (src[k][y * W + x].a < 255 && fill[k][y * W + x].a > 0) return false;
                    return true;
                }

                var perK = new List<RectInt>[K];
                var left = new List<RectInt>[K];
                Parallel.For(0, K, k =>
                {
                    perK[k] = new List<RectInt>();
                    left[k] = new List<RectInt>();
                    foreach (var r in UnitRects(diff[k], W, H, B, UnitWhole))
                    {
                        int n = 0;
                        float worst = 0;
                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                                if (diff[k][y * W + x])
                                {
                                    n++;
                                    worst = Math.Max(worst, asked[k] != null && asked[k][y * W + x] ? float.MaxValue : useCommon ? 0 : residual[k][y * W + x]);
                                }

                        if (!useCommon && (n < PaletteUnitPixels || worst <= settings.sameSpotDeltaE)) continue;
                        (Clear(k, r) ? perK[k] : left[k]).Add(r);
                    }
                });
                var units = perK.SelectMany((l, k) => l.Select(r => (k, r))).ToList();
                if (units.Count < 2) return;
                float tol = Mathf.Clamp(settings.sharedTolerance, 1, 50) / 100f * UnitTolerance;
                var (slots, places) = ShareUnits(units, src, W, H, tol, true, Clear);
                double bytes = OwnBytes(slots.Select(s => s.r), 0, DiceLayout.PadHalf, fb) + places.Count * (double)SpriteQuadBytes;
                // 切り出せなかった所は、格子のブロックになる
                bytes += left.Sum(l => l.Sum(r => (double)r.width * r.height)) * 16.0 / (fb * fb) * 1.2;
                if (slots.Count >= units.Count || bytes >= bestBytes) return;
                bestBytes = bytes;
                note = $"{units.Count} pieces -> {slots.Count} pictures in {places.Count} places{(useCommon ? $" (common picture, {agree:P0} the same)" : "")}, {left.Sum(l => l.Count)} left to the grid";
                var u = new PaletteUnits { left = left, slots = slots, places = places, pics = src, drawn = src, w = W, h = H, cover = new bool[K][], rest = new bool[K][], fill = new Color32[K][],
                    restResidual = residual ?? diff.Select(d => d.Select(v => v ? 1000f : 0f).ToArray()).ToArray() };
                Parallel.For(0, K, k =>
                {
                    var c = u.cover[k] = new bool[N];
                    foreach (var p in places)
                        if ((p.mask >> k & 1) != 0)
                            for (int y = p.rect.yMin; y < p.rect.yMax; y++)
                                for (int x = p.rect.xMin; x < p.rect.xMax; x++) c[y * W + x] = true;
                    var rest = u.rest[k] = new bool[N];
                    if (useCommon)
                    {
                        foreach (var r in left[k])
                            for (int y = r.yMin; y < r.yMax; y++)
                                for (int x = r.xMin; x < r.xMax; x++) rest[y * W + x] = diff[k][y * W + x];
                    }
                    else
                        for (int i = 0; i < N; i++) rest[i] = diff[k][i] && !c[i];
                    // 下になる共通のブロック: 共通の絵、またはほかの色違いの絵の色をまわりへ合わせたもの
                    var o = u.fill[k] = (Color32[])src[k].Clone();
                    float[] R = null;
                    if (!useCommon && c.Any(v => v))
                    {
                        float[] P = Rgb(src[k]), T = Rgb(fill[k]);
                        R = Membrane(P, T, c, W, H, src[k].Select(v => v.a / 255f).ToArray(), fill[k].Select(v => v.a / 255f).ToArray());
                    }

                    for (int i = 0; i < N; i++)
                        if (c[i]) o[i] = R == null ? fill[k][i] : new Color32((byte)(R[i * 3] * 255 + 0.5f), (byte)(R[i * 3 + 1] * 255 + 0.5f), (byte)(R[i * 3 + 2] * 255 + 0.5f), fill[k][i].a);
                });
                best = u;
            }

            static float[] Rgb(Color32[] p)
            {
                var f = new float[p.Length * 3];
                for (int i = 0; i < p.Length; i++) (f[i * 3], f[i * 3 + 1], f[i * 3 + 2]) = (p[i].r / 255f, p[i].g / 255f, p[i].b / 255f);
                return f;
            }
        }

        /// <summary>切り出した絵のうち、拡大記録するもの: 描く所すべての誤差の減り (得) が、増える容量 (損) より大きいもの。rend = 1 回目に描かれた絵。</summary>
        internal static int PlanUnits(PaletteUnits u, Color32[][] rend, SpriteVariantBuildSettings s, double reduce, Func<Color32, Color32, double> err)
        {
            if (rend == null || rend.Length != u.pics.Length || rend.Any(r => r == null || r.Length != u.w * u.h)) return 0;
            int fb = SVCFormats.Block(s.indexBlock), count = 0;
            u.scale = new float[u.slots.Count];
            for (int i = 0; i < u.slots.Count; i++)
            {
                var r = u.slots[i].r;
                u.scale[i] = 1;
                float m = s.MagnifyFactorFor(Math.Max(8, Math.Min(r.width, r.height)));
                double e = 0;
                foreach (var p in u.places.Where(p => p.slot == i))
                    for (int k = 0; k < u.pics.Length; k++)
                        if ((p.mask >> k & 1) != 0)
                            for (int y = p.rect.yMin; y < p.rect.yMax; y++)
                                for (int x = p.rect.xMin; x < p.rect.xMax; x++) e += err(u.pics[k][y * u.w + x], rend[k][y * u.w + x]);
                double Bytes(double d) => (double)DiceLayout.CellSize((int)Math.Round(r.width * d), fb) * DiceLayout.CellSize((int)Math.Round(r.height * d), fb) * 16 / (fb * fb);
                if (e * reduce / Math.Max(1e-6, s.magnifyLambda) <= Bytes(m) - Bytes(1)) continue;
                u.scale[i] = m;
                count++;
            }

            return count;
        }
    }
}
