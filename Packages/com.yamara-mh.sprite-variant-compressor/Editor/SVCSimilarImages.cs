using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 一括ビルドの組を、画像を見比べて自動で作る。大きさが同じ画像のうち、形 (不透明度) と、輪郭の位置または色の分かれ方が似ているものを色違いとみなす。
    /// 続けて、名前から同じ色違いの別の部品 (サブアセット) と分かる組を 1 つにまとめる。
    /// </summary>
    public static class SVCSimilarImages
    {
        /// <summary>似ている度 (0〜1) の下限の既定値。色違いは 0.9 以上、明るさの大きく違う色違い (昼と夜など) は 0.8 前後、別の絵は 0.6 以下になることが多い。</summary>
        public const float DefaultThreshold = 0.8f;
        /// <summary>見比べるときの大きさ。</summary>
        const int N = 48;
        /// <summary>1 セットにまとめるサブアセットの数の上限。これより多ければ、部品ではなく別々の品物が並んでいるとみなしてまとめない。</summary>
        const int MaxSubs = 8;

        sealed class Sig
        {
            public string path, dir, name;
            public int w, h;
            public float[] c;          // 乗算済み RGBA
            public float[] edge;       // 輪郭の強さの平方根
            public float edgeNorm, edgeMean;
            public int[] key;          // 色の区分 (各色 10 段)
        }

        static readonly Dictionary<string, Sig> s_cache = new Dictionary<string, Sig>();

        /// <summary>組に分ける (作らない)。1 枚だけの画像は組にしない (alone に数を返す)。組の名前は、辞書順で先頭の画像の名前。</summary>
        public static List<SVCBatch.Group> Plan(string folder, float threshold, string output, bool recursive, bool acrossFolders, bool subAssets, out int alone)
        {
            var sigs = new List<Sig>();
            var paths = SVCBatch.FindImages(folder, recursive).Where(IsPicture).ToList();
            try
            {
                for (int i = 0; i < paths.Count; i++)
                {
                    string key = paths[i] + "|" + AssetDatabase.GetAssetDependencyHash(paths[i]);
                    if (!s_cache.TryGetValue(key, out var s))
                    {
                        if (EditorUtility.DisplayCancelableProgressBar("Sprite Variant Compressor", SVCLoc.T($"画像を調べています {i + 1}/{paths.Count}: ", $"Reading images {i + 1}/{paths.Count}: ") + Path.GetFileName(paths[i]), i / (float)paths.Count))
                            throw new OperationCanceledException(SVCLoc.T("中止しました。", "Canceled."));
                        var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(paths[i]);
                        if (tex == null) continue;
                        s_cache[key] = s = Make(paths[i], tex);
                    }

                    sigs.Add(s);
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            var clusters = new List<List<Sig>>();
            foreach (var b in sigs.GroupBy(s => (s.w, s.h, acrossFolders ? "" : s.dir))) clusters.AddRange(Cluster(b.ToList(), threshold));
            var sets = subAssets ? MergeParts(clusters) : clusters.Select(c => (images: c, pattern: "")).ToList();
            alone = sets.Where(s => s.images.Count < 2).Sum(s => s.images.Count);

            if (string.IsNullOrWhiteSpace(output)) output = "{dir}/{set}";
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var res = new List<SVCBatch.Group>();
            foreach (var (images, pattern) in sets.Where(s => s.images.Count > 1).OrderBy(s => s.images.Min(x => x.path, StringComparer.Ordinal), StringComparer.Ordinal))
            {
                var ps = images.Select(s => s.path).OrderBy(p => p, StringComparer.Ordinal).ToArray();
                string set = Path.GetFileNameWithoutExtension(ps[0]);
                string o = output.Replace("{dir}", Path.GetDirectoryName(ps[0])?.Replace('\\', '/')).Replace("{set}", set).Replace('\\', '/'), ext = "." + SvcSetFile.Extension;
                if (o.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) o = o.Substring(0, o.Length - ext.Length);
                string unique = o;
                for (int n = 2; !used.Add(unique); n++) unique = o + "_" + n;
                res.Add(new SVCBatch.Group { set = set, output = unique + ext, images = ps, subAssetPattern = pattern });
            }

            return res;
        }

        static string Min(this IEnumerable<Sig> s, Func<Sig, string> f, StringComparer c) => s.Select(f).OrderBy(x => x, c).First();

        /// <summary>絵として読み込まれた画像ファイルか (法線マップ・ライトマップ・.svcset の中のテクスチャなどは除く)。</summary>
        static bool IsPicture(string path) => AssetImporter.GetAtPath(path) is TextureImporter t &&
                                              (t.textureType == TextureImporterType.Default || t.textureType == TextureImporterType.Sprite || t.textureType == TextureImporterType.GUI);

        // ------------------------------------------------------------------ 似ている度
        static Sig Make(string path, Texture2D tex)
        {
            var px = TextureUtil.ReadSourcePixels(tex, out int w, out int h);
            var s = new Sig { path = path, dir = Path.GetDirectoryName(path)?.Replace('\\', '/'), name = Path.GetFileNameWithoutExtension(path), w = w, h = h, c = new float[N * N * 4], edge = new float[N * N], key = new int[N * N] };
            Parallel.For(0, N, y =>
            {
                int y0 = y * h / N, y1 = Math.Max(y0 + 1, (y + 1) * h / N);
                for (int x = 0; x < N; x++)
                {
                    int x0 = x * w / N, x1 = Math.Max(x0 + 1, (x + 1) * w / N);
                    long r = 0, g = 0, b = 0, a = 0;
                    for (int j = y0; j < y1; j++)
                        for (int i = x0; i < x1; i++)
                        {
                            var p = px[j * w + i];
                            r += p.r * p.a;
                            g += p.g * p.a;
                            b += p.b * p.a;
                            a += p.a;
                        }

                    float n = (y1 - y0) * (float)(x1 - x0) * 255f;
                    int q = (y * N + x) * 4;
                    s.c[q] = r / (n * 255f);
                    s.c[q + 1] = g / (n * 255f);
                    s.c[q + 2] = b / (n * 255f);
                    s.c[q + 3] = a / n;
                }
            });
            float sum = 0, sq = 0;
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    int q = y * N + x, r = y * N + Math.Min(N - 1, x + 1), u = Math.Min(N - 1, y + 1) * N + x;
                    float dx = 0, dy = 0;
                    for (int c = 0; c < 4; c++)
                    {
                        dx = Math.Max(dx, Math.Abs(s.c[r * 4 + c] - s.c[q * 4 + c]));
                        dy = Math.Max(dy, Math.Abs(s.c[u * 4 + c] - s.c[q * 4 + c]));
                    }

                    s.edge[q] = Mathf.Sqrt(dx + dy);
                    sum += s.edge[q];
                    sq += dx + dy;
                    s.key[q] = (int)(s.c[q * 4] * 9.99f) * 100 + (int)(s.c[q * 4 + 1] * 9.99f) * 10 + (int)(s.c[q * 4 + 2] * 9.99f);
                }

            s.edgeNorm = sq;
            s.edgeMean = sum;
            return s;
        }

        /// <summary>似ている度 (0〜1) = 形の重なり × (輪郭の位置の似かた と、相手の色から色を言い当てられる度合い の大きい方)。</summary>
        static float Similarity(Sig a, Sig b)
        {
            float mn = 0, mx = 0, dot = 0;
            for (int q = 0; q < N * N; q++)
            {
                float x = a.c[q * 4 + 3], y = b.c[q * 4 + 3];
                mn += Math.Min(x, y);
                mx += Math.Max(x, y);
                dot += a.edge[q] * b.edge[q];
            }

            float shape = mx > 1e-6f ? mn / mx : 1f, norm = Mathf.Sqrt(a.edgeNorm * b.edgeNorm);
            float edge = 0;
            if (norm > 1e-6f)
            {
                // 輪郭の位置に関係が無くても出る値を引く
                float chance = a.edgeMean * b.edgeMean / (N * N) / norm;
                edge = Mathf.Clamp01((dot / norm - chance) / Math.Max(1f - chance, 1e-6f));
            }

            return shape * Math.Max(edge, (Predict(a, b) + Predict(b, a)) * 0.5f);
        }

        /// <summary>a の色の区分ごとの平均で、b の色をどれだけ言い当てられるか (0〜1)。</summary>
        static float Predict(Sig a, Sig b)
        {
            var sum = new float[1000 * 4];
            float mr = 0, mg = 0, mb = 0;
            int n = 0;
            bool In(int q) => a.c[q * 4 + 3] > 0.05f || b.c[q * 4 + 3] > 0.05f;
            for (int q = 0; q < N * N; q++)
            {
                if (!In(q)) continue;
                int k = a.key[q] * 4;
                sum[k] += b.c[q * 4];
                sum[k + 1] += b.c[q * 4 + 1];
                sum[k + 2] += b.c[q * 4 + 2];
                sum[k + 3]++;
                mr += b.c[q * 4];
                mg += b.c[q * 4 + 1];
                mb += b.c[q * 4 + 2];
                n++;
            }

            if (n < 8) return 0;
            mr /= n;
            mg /= n;
            mb /= n;
            float err = 0, var = 0;
            for (int q = 0; q < N * N; q++)
            {
                if (!In(q)) continue;
                int k = a.key[q] * 4;
                float r = b.c[q * 4], g = b.c[q * 4 + 1], l = b.c[q * 4 + 2], m = sum[k + 3];
                float v = (r - mr) * (r - mr) + (g - mg) * (g - mg) + (l - mb) * (l - mb);
                var += v;
                if (m < 1.5f)
                {
                    err += v; // 自分しかいない区分では言い当てたことにならない
                    continue;
                }

                float dr = r - sum[k] / m, dg = g - sum[k + 1] / m, db = l - sum[k + 2] / m, f = m / (m - 1);
                err += (dr * dr + dg * dg + db * db) * f * f;
            }

            return 1f - Mathf.Clamp01(err / Math.Max(var, 1e-3f * n));
        }

        /// <summary>同じ大きさの画像を分ける: 名前の順に、これまでの組のうち平均で一番似ているものへ入れる (下限より似ていなければ新しい組)。</summary>
        static List<List<Sig>> Cluster(List<Sig> items, float threshold)
        {
            int n = items.Count;
            var sim = new float[n][];
            Parallel.For(0, n, i =>
            {
                sim[i] = new float[i];
                for (int j = 0; j < i; j++) sim[i][j] = Similarity(items[i], items[j]);
            });
            var res = new List<List<int>>();
            for (int i = 0; i < n; i++)
            {
                List<int> best = null;
                float bs = threshold;
                foreach (var c in res)
                {
                    float m = c.Average(j => sim[i][j]);
                    if (m < bs) continue;
                    bs = m;
                    best = c;
                }

                if (best != null) best.Add(i);
                else res.Add(new List<int> { i });
            }

            return res.Select(c => c.Select(i => items[i]).ToList()).ToList();
        }

        // ------------------------------------------------------------------ サブアセット
        /// <summary>組の画像の名前を、同じところ (前 pre・後ろ post) と、色違いごとに変わるところ (vary) に分けたもの。</summary>
        sealed class Names
        {
            public List<Sig> images;
            public string dir, pre, post;
            public string[] vary;
        }

        static Names Split(List<Sig> c)
        {
            if (c.Count < 2 || c.Any(s => s.dir != c[0].dir)) return null;
            var t = c.Select(s => SubAssets.Tokens(s.name)).ToList();
            int min = t.Min(x => x.Count), p = 0, q = 0;
            while (p < min - 1 && t.All(x => x[p] == t[0][p])) p++;
            while (q < min - 1 - p && t.All(x => x[x.Count - 1 - q] == t[0][t[0].Count - 1 - q])) q++;
            var v = t.Select(x => string.Concat(x.Skip(p).Take(x.Count - p - q))).ToArray();
            if (v.Distinct().Count() != v.Length) return null;
            return new Names { images = c, dir = c[0].dir, pre = string.Concat(t[0].Take(p)), post = string.Concat(t[0].Skip(t[0].Count - q)), vary = v };
        }

        /// <summary>同じフォルダの組のうち、色違いの名前が共通で、残りの名前だけが違うもの (red_1・blue_1 と red_2・blue_2 など) を 1 セットにまとめる。</summary>
        static List<(List<Sig> images, string pattern)> MergeParts(List<List<Sig>> clusters)
        {
            var res = new List<(List<Sig>, string)>();
            var names = clusters.Select(Split).Where(x => x != null).ToList();
            var loose = clusters.Where(c => c.Count == 1).Select(c => c[0]).ToList();
            var done = new HashSet<List<Sig>>();
            foreach (var a in names)
            {
                if (done.Contains(a.images)) continue;
                var va = new HashSet<string>(a.vary);
                bool Same(Names b)
                {
                    int n = b.vary.Count(va.Contains);
                    return n >= 2 && n * 2 >= Math.Max(va.Count, b.vary.Length);
                }

                var open = names.Where(b => b != a && !done.Contains(b.images) && b.dir == a.dir && Same(b)).ToList();
                // 色違いの名前の後ろに部品の名前 (red_top・red_pants)
                var right = a.post.Length > 0 ? open.Where(b => b.pre == a.pre && b.post.Length > 0).ToList() : new List<Names>();
                // 前に部品の名前 (coat01_top_red・coat01_pants_red)。色違いが番号だけ (coat_1・hat_1) や、共通の名前が無いものは、別の品物とみなす
                string head = SubAssets.Tokens(a.pre)[0];
                var left = a.pre.Length > 0 && !a.vary.All(v => v.Trim(SubAssets.Separators).All(char.IsDigit))
                    ? open.Where(b => b.post == a.post && b.pre != a.pre && b.pre.Length > 0 && SubAssets.Tokens(b.pre)[0] == head).ToList() : new List<Names>();
                bool onLeft = right.Count == 0 && left.Count > 0;
                var parts = new List<Names> { a };
                parts.AddRange(onLeft ? left : right);
                // (画像, 左, 右) — 左と右の片方が色違い、もう片方が部品
                var cells = new List<(Sig s, string l, string r)>();
                foreach (var b in parts)
                    for (int i = 0; i < b.images.Count; i++)
                        cells.Add(onLeft ? (b.images[i], b.pre, b.vary[i] + b.post) : (b.images[i], b.pre + b.vary[i], b.post));
                // 色違いの無い (1 枚だけの) 部品
                if (!onLeft && a.post.Length > 0)
                {
                    var posts = new HashSet<string>(parts.Select(b => b.post));
                    foreach (var s in loose)
                    {
                        if (s.dir != a.dir || done.Any(d => d.Count == 1 && d[0] == s)) continue;
                        string l = parts.SelectMany(b => b.vary).Distinct().Select(v => a.pre + v).Where(x => s.name.StartsWith(x, StringComparison.Ordinal) && s.name.Length > x.Length)
                            .OrderByDescending(x => x.Length).FirstOrDefault();
                        if (l == null || l[l.Length - 1] != a.vary[0][a.vary[0].Length - 1] && !SubAssets.Separators.Contains(l[l.Length - 1])) continue;
                        string r = s.name.Substring(l.Length);
                        if (SubAssets.Tokens(r).Count == SubAssets.Tokens(a.post).Count && posts.Add(r)) cells.Add((s, l, r));
                    }
                }

                int subs = cells.Select(c => onLeft ? c.l : c.r).Distinct().Count();
                string pattern = subs is > 1 and <= MaxSubs ? Pattern(cells, onLeft) : null;
                done.Add(a.images);
                if (pattern == null)
                {
                    res.Add((a.images, ""));
                    continue;
                }

                var all = cells.Select(c => c.s).ToList();
                foreach (var b in parts) done.Add(b.images);
                foreach (var c in clusters.Where(c => c.Count == 1 && all.Contains(c[0]))) done.Add(c);
                res.Add((all, pattern));
            }

            res.AddRange(clusters.Where(c => !done.Contains(c)).Select(c => (c, "")));
            return res;
        }

        /// <summary>組 (色違い) とサブアセットに分ける正規表現。うまく分けられなければ null。</summary>
        static string Pattern(List<(Sig s, string l, string r)> cells, bool onLeft)
        {
            var lr = cells.Select(c =>
            {
                string l = c.l.TrimEnd(SubAssets.Separators), r = c.r.TrimStart(SubAssets.Separators);
                return (l, r, c.l.Substring(l.Length) + c.r.Substring(0, c.r.Length - r.Length));
            }).ToList();
            if (lr.Any(x => x.l.Length == 0 || x.r.Length == 0)) return null;
            var names = cells.Select(c => c.s.name).ToList();
            string p = SubAssets.Build(names, lr, lr.Select(x => x.l).Distinct().ToList(), lr.Select(x => x.r).Distinct().ToList(), onLeft);
            return SubAssets.Parse(names, p).error == null ? p : null;
        }
    }
}
