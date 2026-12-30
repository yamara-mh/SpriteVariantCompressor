using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>1 セットに入れる Sprite (サブアセット) 1 つ分。</summary>
    [Serializable]
    public sealed class SvcPart
    {
        public string name;
        // まとめた画像 (縮小する前) での位置と大きさ。左下が原点
        public int x, y, w, h;
        public float ppu = 100f;                        // 元画像の Pixels Per Unit (縮小する前)
        public Vector2 pivot = new Vector2(0.5f, 0.5f); // この Sprite の範囲での 0〜1
        // Physics Shape (この Sprite の元画像の画素座標。x, y の並びと、形ごとの点の数)
        public float[] shape;
        public int[] shapeCounts;
    }

    /// <summary>
    /// 1 セットに複数の Sprite (サブアセット) を入れる。画像の名前に正規表現を当て、組 (色違い。グループ group) とサブアセット (Sprite。グループ sub) に分け、
    /// 組ごとにサブアセットを 1 枚にまとめた画像を作って、あとは単体の画像と同じく「色違い画像」としてビルドする。まとめ方はどの組でも同じ。
    /// できた四角形をサブアセットの範囲で分けて、Sprite を 1 つずつ作る (DicedSprite)。インデックス・パレット・マテリアルは共通。
    /// </summary>
    public static class SubAssets
    {
        public const string GroupName = "group", SubName = "sub";

        /// <summary>サブアセットどうしのすき間 (縮小したあとの画素)。半分ずつがそれぞれの範囲で、広げた縁・のりしろ・補間が混ざらない。</summary>
        const int Gap = 4;

        /// <summary>組 × サブアセットの表。images[組][サブアセット] = 画像の番号 (無ければ -1)。</summary>
        public sealed class Table
        {
            public string[] groups, subs;
            public int[][] images;
            /// <summary>画像の無い組み合わせの数 (images が -1。ビルドでは、ほかの組の絵を使う)。</summary>
            public int missing;
            /// <summary>使えない理由 (無ければ null)。</summary>
            public string error;
        }

        /// <summary>名前に正規表現を当てて、組とサブアセットに分ける。group が無ければ全部を 1 つの組とする。</summary>
        public static Table Parse(IList<string> names, string pattern)
        {
            var t = new Table { groups = Array.Empty<string>(), subs = Array.Empty<string>(), images = Array.Empty<int[]>() };
            Regex re;
            try
            {
                re = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException e)
            {
                t.error = SVCLoc.T("サブアセットの正規表現が正しくありません: ", "Invalid sub-asset regex: ") + e.Message;
                return t;
            }

            var gn = re.GetGroupNames();
            if (!gn.Contains(SubName))
            {
                t.error = SVCLoc.T("サブアセットの正規表現に (?<sub>…) がありません。", "The sub-asset regex has no (?<sub>…) group.");
                return t;
            }

            bool hasGroup = gn.Contains(GroupName);
            var groups = new List<string>();
            var subs = new List<string>();
            var cells = new Dictionary<(string, string), int>();
            var errors = new List<string>();
            for (int i = 0; i < names.Count; i++)
            {
                Match m;
                try
                {
                    m = re.Match(names[i]);
                }
                catch (RegexMatchTimeoutException)
                {
                    t.error = SVCLoc.T("サブアセットの正規表現の照合に時間がかかりすぎます。", "The sub-asset regex takes too long to match.");
                    return t;
                }

                if (!m.Success || m.Groups[SubName].Value.Length == 0)
                {
                    errors.Add(SVCLoc.T($"当てはまらない: {names[i]}", $"no match: {names[i]}"));
                    continue;
                }

                string g = hasGroup ? m.Groups[GroupName].Value : "", s = m.Groups[SubName].Value;
                if (!groups.Contains(g)) groups.Add(g);
                if (!subs.Contains(s)) subs.Add(s);
                if (cells.TryGetValue((g, s), out int j)) errors.Add(SVCLoc.T($"重なり: {names[j]} と {names[i]}", $"duplicate: {names[j]} and {names[i]}"));
                else cells[(g, s)] = i;
            }

            t.groups = groups.ToArray();
            t.subs = subs.ToArray();
            t.images = groups.Select(g => subs.Select(s => cells.TryGetValue((g, s), out int i) ? i : -1).ToArray()).ToArray();
            t.missing = t.images.Sum(g => g.Count(i => i < 0));
            if (errors.Count > 0)
                t.error = SVCLoc.T("サブアセットの正規表現で、うまく分けられない画像があります。\n", "The sub-asset regex can't split some of the images.\n") +
                          string.Join("\n", errors.Take(6)) + (errors.Count > 6 ? $"\n… (+{errors.Count - 6})" : "");
            return t;
        }

        /// <summary>画像の無い組み合わせの一覧 (表示用)。</summary>
        public static string MissingList(Table t, int max = 8)
        {
            var all = Missing(t);
            return string.Join(", ", all.Take(max)) + (all.Length > max ? $" … (+{all.Length - max})" : "");
        }

        internal static string[] Missing(Table t) => t.groups.SelectMany((g, k) => t.subs.Where((_, n) => t.images[k][n] < 0)
            .Select(s => SVCLoc.T($"「{g}」の「{s}」", $"\"{s}\" of \"{g}\""))).ToArray();

        /// <summary>(?&lt;group&gt;…) と (?&lt;sub&gt;…) を入れ替える。</summary>
        public static string Swap(string pattern) => pattern.Replace("(?<group>", "(?<_>").Replace("(?<sub>", "(?<group>").Replace("(?<_>", "(?<sub>");

        // ------------------------------------------------------------------ 正規表現の推測
        /// <summary>
        /// 画像の名前から、組とサブアセットに分ける正規表現を推測する。分け方は「組 × サブアセットがなるべくそろう」ものを先にし、
        /// どちらが組 (色違い) かは絵で決める (色違いどうしは大きさと形が似ている)。絵で決まらなければ、前の方を組 (大分類)、後ろの方をサブアセット (小分類) とする。
        /// current (今の正規表現) があれば、それとは分かれ方の違う次の候補を返す (続けて呼ぶと一巡する)。単体の画像の色違いは空。
        /// again = 続けて呼んだ (今の空欄は、入力前ではなく選んだ候補)。
        /// </summary>
        public static string Guess(IList<Texture2D> images, string current, bool again, out string message)
        {
            var names = images.Select(x => x.name).ToList();
            if (names.Count < 2 || names.Distinct().Count() != names.Count)
            {
                message = SVCLoc.T("名前の違う画像を 2 枚以上入れてください。", "Add two or more images with different names.");
                return "";
            }

            var cands = Candidates(names, images.Select(Silhouette).ToList());
            int next = 0;
            if (again || !string.IsNullOrEmpty(current))
            {
                string key = KeyOf(names, current);
                int at = cands.FindIndex(c => KeyOf(names, c) == key);
                next = (at + 1) % cands.Count; // 一覧に無い分け方なら最初の候補から
            }

            string pattern = cands[next];
            string what;
            if (pattern.Length == 0) what = SVCLoc.T("1 つの絵の色違い (空欄)", "color variants of one image (empty)");
            else
            {
                var t = Parse(names, pattern);
                what = !pattern.Contains("(?<" + GroupName + ">") ? SVCLoc.T($"色違いの無い、別々の Sprite {names.Count} 個", $"{names.Count} separate sprites without color variants")
                    : SVCLoc.T($"色違い {t.groups.Length} × Sprite {t.subs.Length}", $"{t.groups.Length} variants × {t.subs.Length} sprites") + (t.missing > 0 ? SVCLoc.T($" (画像の無い箇所 {t.missing})", $" ({t.missing} missing)") : "");
            }

            message = SVCLoc.T($"候補 {next + 1}/{cands.Count}: {what}。もう一度押すと、ほかの候補になります。", $"Candidate {next + 1}/{cands.Count}: {what}. Press again for another one.");
            return pattern;
        }

        /// <summary>分かれ方を表すキー (書き方が違っても、同じ分け方なら同じ)。</summary>
        static string KeyOf(List<string> names, string pattern)
        {
            if (string.IsNullOrEmpty(pattern)) return "";
            var t = Parse(names, pattern);
            if (t.error != null) return "!" + pattern;
            var cell = new string[names.Count];
            for (int g = 0; g < t.groups.Length; g++)
                for (int s = 0; s < t.subs.Length; s++)
                    if (t.images[g][s] >= 0) cell[t.images[g][s]] = g + ":" + s;
            return string.Join(",", cell);
        }

        /// <summary>ありそうな順の、分け方の候補 (分かれ方の同じものは 1 つに)。</summary>
        static List<string> Candidates(List<string> names, List<(int w, int h, float[] a)> sil)
        {
            var tokens = names.Select(Tokens).ToList();
            int maxT = tokens.Max(t => t.Count);
            // 空欄 (1 つの絵の色違い) と、全部が別々の Sprite。絵が似ていれば前者、似ていなければ後者が先
            string separate = $"^(?<{SubName}>.+)$";
            bool alike = Similarity(names.Select(_ => "").ToList(), sil) > 0.8;
            var list = new List<(string pattern, double score)> { ("", alike ? 0 : -20), (separate, alike ? -20 : 0) };
            for (int n = 1; n < maxT; n++)
                foreach (bool fromEnd in new[] { true, false })
                {
                    var lr = new List<(string l, string r, string sep)>();
                    foreach (var t in tokens)
                    {
                        if (t.Count <= n) break;
                        int cut = fromEnd ? t.Count - n : n;
                        string l = string.Concat(t.Take(cut)), r = string.Concat(t.Skip(cut));
                        string lt = l.TrimEnd(Separators), sep = l.Substring(lt.Length);
                        string rt = r.TrimStart(Separators);
                        sep += r.Substring(0, r.Length - rt.Length);
                        if (lt.Length == 0 || rt.Length == 0) break;
                        lr.Add((lt, rt, sep));
                    }

                    if (lr.Count != names.Count) continue;
                    var ls = lr.Select(x => x.l).Distinct().ToList();
                    var rs = lr.Select(x => x.r).Distinct().ToList();
                    if (ls.Count < 2 || rs.Count < 2 || lr.Select(x => (x.l, x.r)).Distinct().Count() != names.Count) continue;
                    if (ls.Count == names.Count || rs.Count == names.Count) continue; // どちらかが 1 枚ずつ全部違う: 組み合わせになっていない
                    double fill = names.Count / (double)(ls.Count * rs.Count);

                    // 左が同じもの (= 左がサブアセットなら色違いどうし) の似かたと、右が同じものの似かた
                    double simL = Similarity(lr.Select(x => x.l).ToList(), sil), simR = Similarity(lr.Select(x => x.r).ToList(), sil);
                    // 名前はたいてい「大分類_小分類」(red_1, red_2 …) の順なので、絵で決まらなければ前を組、後ろをサブアセットにする
                    bool subLeft = Math.Abs(simL - simR) > 0.05 && simL > simR;
                    // そろっていること > 色違いどうしが似ていること > 区切り文字で分かれていること。半分もそろわないものは、空欄・別々より後
                    double score = (fill >= 0.5 ? 20 : -20) + fill * 10 + Math.Max(simL, simR) * 2 + (lr.All(x => x.sep.Length > 0) ? 0.5 : 0) - n * 0.1;
                    list.Add((Build(names, lr, ls, rs, subLeft), score));
                    list.Add((Build(names, lr, ls, rs, !subLeft), score - (fill >= 0.5 ? 35 : 10))); // 色違いとサブアセットが逆のもの
                }

            var seen = new HashSet<string>();
            return list.OrderByDescending(x => x.score).Select(x => x.pattern).Where(p => seen.Add(KeyOf(names, p))).ToList();
        }

        internal static readonly char[] Separators = { '_', '-', ' ', '.', '(', ')', '[', ']' };

        static bool IsNumber(string s) => s.All(char.IsDigit);

        /// <summary>名前を、区切り文字・数字・大文字の始まりで分ける (つなげると元に戻る。区切り文字は前の語に付ける)。</summary>
        internal static List<string> Tokens(string s)
        {
            var r = new List<string>();
            int st = 0;
            for (int i = 1; i < s.Length; i++)
            {
                char a = s[i - 1], b = s[i];
                bool sa = Separators.Contains(a), sb = Separators.Contains(b);
                bool cut = sa && !sb
                           || !sa && !sb && char.IsDigit(a) != char.IsDigit(b)
                           || char.IsLower(a) && char.IsUpper(b)
                           || char.IsUpper(a) && char.IsUpper(b) && i + 1 < s.Length && char.IsLower(s[i + 1]);
                if (!cut) continue;
                r.Add(s.Substring(st, i - st));
                st = i;
            }

            r.Add(s.Substring(st));
            return r;
        }

        /// <summary>正規表現にする: 区切り文字・数字で分かれるなら一般的な形、そうでなければ出てきた語を並べる。元の分け方と同じになるものを使う。</summary>
        internal static string Build(IList<string> names, List<(string l, string r, string sep)> lr, List<string> ls, List<string> rs, bool subLeft)
        {
            string ln = subLeft ? SubName : GroupName, rn = subLeft ? GroupName : SubName;
            string Alt(IEnumerable<string> v) => string.Join("|", v.OrderByDescending(x => x.Length).ThenBy(x => x, StringComparer.Ordinal).Select(Regex.Escape));
            var seps = lr.Select(x => x.sep).Distinct().ToList();
            string sep = seps.Count == 1 ? Regex.Escape(seps[0]) : "(?:" + Alt(seps) + ")";
            var cands = new List<string>();
            if (rs.All(IsNumber)) cands.Add($@"^(?<{ln}>.*\D){sep}(?<{rn}>\d+)$".Replace(@".*\D)", sep.Length > 0 ? ".+)" : @".*\D)"));
            if (ls.All(IsNumber)) cands.Add($@"^(?<{ln}>\d+){sep}(?<{rn}>.+)$");
            if (seps.All(x => x.Length > 0))
            {
                cands.Add($"^(?<{ln}>.+){sep}(?<{rn}>[^_\\-. ]+)$");
                cands.Add($"^(?<{ln}>[^_\\-. ]+){sep}(?<{rn}>.+)$");
            }

            string exact = $"^(?<{ln}>{Alt(ls)}){sep}(?<{rn}>{Alt(rs)})$";
            foreach (var c in cands)
            {
                var re = new Regex(c);
                bool same = true;
                for (int i = 0; i < names.Count && same; i++)
                {
                    var m = re.Match(names[i]);
                    same = m.Success && m.Groups[ln].Value == lr[i].l && m.Groups[rn].Value == lr[i].r;
                }

                if (same) return c;
            }

            return exact;
        }

        const int SilN = 32;

        /// <summary>形の目安: 縦横の画素数と、32 × 32 に縮めた不透明度。</summary>
        static (int w, int h, float[] a) Silhouette(Texture2D tex)
        {
            var px = TextureUtil.ReadSourcePixels(tex, out int w, out int h);
            var a = new float[SilN * SilN];
            var n = new int[SilN * SilN];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int c = y * SilN / h * SilN + x * SilN / w;
                    a[c] += px[y * w + x].a / 255f;
                    n[c]++;
                }

            for (int i = 0; i < a.Length; i++) a[i] /= Math.Max(1, n[i]);
            return (w, h, a);
        }

        /// <summary>同じ語の画像どうしの、形の似かた (0〜1) の平均。大きさが違えば 0。</summary>
        static double Similarity(List<string> keys, List<(int w, int h, float[] a)> sil)
        {
            double sum = 0;
            int n = 0;
            foreach (var g in keys.Select((k, i) => (k, i)).GroupBy(x => x.k))
            {
                var first = sil[g.First().i];
                foreach (var (_, i) in g.Skip(1))
                {
                    var s = sil[i];
                    n++;
                    if (s.w != first.w || s.h != first.h) continue;
                    double mn = 0, mx = 0;
                    for (int q = 0; q < s.a.Length; q++)
                    {
                        mn += Math.Min(s.a[q], first.a[q]);
                        mx += Math.Max(s.a[q], first.a[q]);
                    }

                    sum += mx > 0 ? mn / mx : 1;
                }
            }

            return n > 0 ? sum / n : 0;
        }

        // ------------------------------------------------------------------ 1 枚にまとめる
        /// <summary>まとめた画像の作り方。</summary>
        internal sealed class Composite
        {
            public Table table;
            public int width, height;
            public SvcPart[] parts;
            public Texture2D[] textures;   // 組ごと。使い終わったら Dispose
            public string[] paths;         // 組ごとの仮のパス (IsComposite。中身は元画像から作り直せる)
            public IList<Texture2D> sources;
            public IList<string> sourcePaths;
            public string[] inputNames;    // ビルドに渡された名前 (まとめる前の画像ごと。入力のハッシュ用)

            public void Dispose()
            {
                foreach (var t in textures)
                    if (t != null) UnityEngine.Object.DestroyImmediate(t);
            }
        }

        const string Prefix = "pvparts:";

        /// <summary>まとめた画像の仮のパスか。</summary>
        public static bool IsComposite(string path) => path != null && path.StartsWith(Prefix, StringComparison.Ordinal);

        /// <summary>仮のパス → 大きさと、サブアセットごとの (x, y, 元画像のパス)。</summary>
        static (int w, int h, (int x, int y, string path)[] parts) Decode(string path)
        {
            var f = path.Substring(Prefix.Length).Split('|');
            var size = f[0].Split(',');
            return (int.Parse(size[0]), int.Parse(size[1]), f.Skip(1).Select(e =>
            {
                var v = e.Split(new[] { ',' }, 3);
                return (int.Parse(v[0]), int.Parse(v[1]), v[2]);
            }).ToArray());
        }

        /// <summary>まとめた画像の仮のパスの中で、サブアセット p の元画像のパス (無ければ null)。</summary>
        internal static string PartSource(string path, SvcPart p) => IsComposite(path) ? Decode(path).parts.FirstOrDefault(q => q.x == p.x && q.y == p.y).path : null;

        /// <summary>元画像の中身を表すキー (変わったら作り直す途中結果のキャッシュ用)。まとめた画像なら、入っている元画像全部。</summary>
        internal static string SourceKey(string path) => IsComposite(path)
            ? path + "|" + string.Join(",", Decode(path).parts.Select(p => AssetDatabase.GetAssetDependencyHash(p.path).ToString()))
            : AssetDatabase.GetAssetDependencyHash(path).ToString();

        /// <summary>元画像のファイルの更新日時 (まとめた画像なら一番新しいもの)。</summary>
        internal static DateTime WriteTime(string path) => IsComposite(path) ? Decode(path).parts.Max(p => File.GetLastWriteTimeUtc(p.path)) : File.GetLastWriteTimeUtc(path);

        /// <summary>まとめた画像を元画像から作る (表示用)。元画像の大きさが変わっていれば、はみ出す所は切る。</summary>
        internal static Color32[] ReadComposite(string path, out int w, out int h)
        {
            var d = Decode(path);
            w = d.w;
            h = d.h;
            var o = new Color32[w * h];
            foreach (var p in d.parts)
            {
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(p.path);
                if (tex == null) continue;
                Blit(TextureUtil.ReadSourcePixels(tex, out int pw, out int ph), pw, ph, o, w, h, p.x, p.y);
            }

            return o;
        }

        static void Blit(Color32[] s, int sw, int sh, Color32[] d, int dw, int dh, int x, int y)
        {
            for (int j = 0; j < sh && y + j < dh; j++) Array.Copy(s, j * sw, d, (y + j) * dw + x, Math.Max(0, Math.Min(sw, dw - x)));
        }

        /// <summary>
        /// 範囲 (x, y, w, h) の端の画素を、外側へ n 画素コピーする (テクスチャの Clamp と同じ)。画像の端で切れている絵 (左右を反転して並べる半身の絵など) が、
        /// すき間の透明な画素と混ざって端で薄くならないようにする。コピーした所は描かない (DicedSprite が元の範囲で四角形を切る)。
        /// </summary>
        static void Bleed(Color32[] d, int dw, int dh, int x, int y, int w, int h, int n)
        {
            for (int j = Math.Max(0, y - n); j < Math.Min(dh, y + h + n); j++)
                for (int i = Math.Max(0, x - n); i < Math.Min(dw, x + w + n); i++)
                {
                    int cx = Math.Min(Math.Max(i, x), x + w - 1), cy = Math.Min(Math.Max(j, y), y + h - 1);
                    if (cx != i || cy != j) d[j * dw + i] = d[cy * dw + cx];
                }
        }

        sealed class Layout
        {
            public RectInt[] rects;
            public int bleed;
            public int mirrorWidth;
        }

        /// <summary>まとめた画像の左端からこの幅に、左右対称なサブアセットが対称線をそろえて縦に並べてある (0 = そうしていない。ふつうの画像も 0)。</summary>
        internal static int MirrorWidth(Texture2D source) => s_layouts.TryGetValue(source, out var l) ? l.mirrorWidth : 0;

        /// <summary>まとめた画像 → サブアセットの範囲。</summary>
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Texture2D, Layout> s_layouts = new();

        /// <summary>画像 px (source の画素) に処理をかける。まとめた画像なら、サブアセットごとに切り出してかけ、すき間も広げ直す。</summary>
        internal static Color32[] EachPart(Color32[] px, int W, int H, Texture2D source, Func<Color32[], RectInt, Color32[]> f)
        {
            if (!s_layouts.TryGetValue(source, out var l)) return f(px, new RectInt(0, 0, W, H));
            var o = (Color32[])px.Clone();
            foreach (var r in l.rects)
            {
                var p = new Color32[r.width * r.height];
                for (int y = 0; y < r.height; y++) Array.Copy(px, (r.y + y) * W + r.x, p, y * r.width, r.width);
                Blit(f(p, r), r.width, r.height, o, W, H, r.x, r.y);
            }

            foreach (var r in l.rects) Bleed(o, W, H, r.x, r.y, r.width, r.height, l.bleed);
            return o;
        }

        /// <summary>組ごとに 1 枚にまとめる。baseData (追加の色違いのベース) があれば、その並べ方に合わせる。</summary>
        internal static Composite Compose(IList<Texture2D> sources, IList<string> sourcePaths, SpriteVariantBuildSettings settings, SvcSetData baseData)
        {
            var t = Parse(sources.Select(s => s.name).ToList(), settings.subAssetPattern);
            if (t.error != null) throw new ArgumentException(t.error);
            int K = t.groups.Length, N = t.subs.Length;
            var px = new Color32[K][][];
            // 画像の無い組み合わせは、その絵がある最初の組のものを使う (インデックスが同じになるので、容量はほとんど増えない)
            var first = Enumerable.Range(0, N).Select(n => t.images.First(g => g[n] >= 0)[n]).ToArray();
            int Image(int k, int n) => t.images[k][n] >= 0 ? t.images[k][n] : first[n];
            int[] w = new int[N], h = new int[N];
            for (int k = 0; k < K; k++)
            {
                px[k] = new Color32[N][];
                for (int n = 0; n < N; n++)
                {
                    int i = Image(k, n);
                    px[k][n] = TextureUtil.ReadSourcePixels(sources[i], out int pw, out int ph);
                    if (k == 0)
                    {
                        w[n] = pw;
                        h[n] = ph;
                    }
                    else if (pw != w[n] || ph != h[n])
                        throw new InvalidOperationException(SVCLoc.T($"サブアセット「{t.subs[n]}」の画像サイズが組によって違います", $"Image sizes of sub-asset \"{t.subs[n]}\" differ between groups") +
                                                            $": {sources[first[n]].name} {w[n]}x{h[n]} / {sources[i].name} {pw}x{ph}");
                }
            }

            var c = new Composite { table = t, sources = sources, sourcePaths = sourcePaths };
            int[] xs, ys;
            int mirrorWidth = 0;
            if (baseData != null)
            {
                // 追加の色違い: インデックスはベースのものなので、同じサブアセットを同じ位置に置く
                if (!baseData.HasParts) throw new InvalidOperationException(SVCLoc.T("ベースのセットにサブアセットがありません", "The base set has no sub-assets"));
                c.width = baseData.partsWidth;
                c.height = baseData.partsHeight;
                xs = new int[N];
                ys = new int[N];
                for (int n = 0; n < N; n++)
                {
                    var bp = baseData.parts.FirstOrDefault(p => p.name == t.subs[n]);
                    if (bp == null || bp.w != w[n] || bp.h != h[n])
                        throw new InvalidOperationException(SVCLoc.T($"サブアセット「{t.subs[n]}」がベースのセットに無いか、大きさが違います", $"Sub-asset \"{t.subs[n]}\" is missing in the base set or has a different size"));
                    xs[n] = bp.x;
                    ys[n] = bp.y;
                }
            }
            else
            {
                int gap = Mathf.CeilToInt(Gap / Mathf.Clamp(settings.downscale, 0.1f, 1f));
                bool mirror = settings.reuseBlocks && settings.diceBlockSize >= 0 && settings.meshType != SVCMeshType.FullRect;
                if (!mirror || !PackMirror(px, w, h, gap, out xs, out ys, out c.width, out c.height, out mirrorWidth))
                    Pack(w, h, gap, out xs, out ys, out c.width, out c.height);
            }

            c.parts = Enumerable.Range(0, N).Select(n =>
            {
                var tex = sources[first[n]];
                var p = new SvcPart { name = t.subs[n], x = xs[n], y = ys[n], w = w[n], h = h[n] };
                SpriteVariantBuilder.PartSpriteInfo(tex, p, settings, Enumerable.Range(0, K).Select(k => px[k][n]).ToArray());
                return p;
            }).ToArray();

            c.textures = new Texture2D[K];
            c.paths = new string[K];
            for (int k = 0; k < K; k++)
            {
                var o = new Color32[c.width * c.height];
                for (int n = 0; n < N; n++) Blit(px[k][n], w[n], h[n], o, c.width, c.height, xs[n], ys[n]);
                int bleed = Mathf.CeilToInt(Gap / Mathf.Clamp(settings.downscale, 0.1f, 1f)) / 2;
                var rects = Enumerable.Range(0, N).Select(n => new RectInt(xs[n], ys[n], w[n], h[n])).ToArray();
                for (int n = 0; n < N; n++) Bleed(o, c.width, c.height, xs[n], ys[n], w[n], h[n], bleed);
                var tex = new Texture2D(c.width, c.height, TextureFormat.RGBA32, false) { name = t.groups[k], hideFlags = HideFlags.HideAndDontSave };
                tex.SetPixels32(o);
                tex.Apply(false, false);
                s_layouts.Add(tex, new Layout { rects = rects, bleed = bleed, mirrorWidth = mirrorWidth });
                c.textures[k] = tex;
                c.paths[k] = Prefix + $"{c.width},{c.height}|" + string.Join("|", Enumerable.Range(0, N).Select(n => $"{xs[n]},{ys[n]},{sourcePaths[Image(k, n)]}"));
            }

            return c;
        }

        /// <summary>
        /// 左右対称なサブアセット (前髪・後ろ髪など) は、対称線をそろえて左端に縦に並べ、残りはその右に並べる。1 枚にまとめた画像の対称線は 1 本しか使えないので、
        /// ただ並べると、どれも左右対称なのに反対側のブロックを反転して共有できない。対称なものが無ければ false。
        /// </summary>
        static bool PackMirror(Color32[][][] px, int[] w, int[] h, int gap, out int[] xs, out int[] ys, out int W, out int H, out int mirrorWidth)
        {
            int n = w.Length;
            xs = new int[n];
            ys = new int[n];
            W = H = mirrorWidth = 0;
            var sum = new int[n];
            var weight = new double[n];
            for (int i = 0; i < n; i++)
            {
                var (v, hor) = MirrorDetector.DetectBoth(px.Select(g => g[i]).ToArray(), w[i], h[i]);
                sum[i] = v.sum;
                if (SpriteVariantBuilder.UsesMirror(v.score, hor.score)) weight[i] = v.score * w[i] * h[i];
            }

            // 対称線が画素の境目 (和が奇数) のものと画素の中央 (偶数) のものは、画素をずらさずにはそろわない。多い方に合わせ、少ない方は半画素ずれた線でも対称なら入れる
            int parity = Enumerable.Range(0, 2).OrderByDescending(p => Enumerable.Range(0, n).Where(i => (sum[i] & 1) == p).Sum(i => weight[i])).First();
            for (int i = 0; i < n; i++)
            {
                if (weight[i] <= 0 || (sum[i] & 1) == parity) continue;
                var img = px.Select(g => g[i]).ToArray();
                float a = MirrorDetector.Score(img, w[i], h[i], sum[i] - 1, true), b = MirrorDetector.Score(img, w[i], h[i], sum[i] + 1, true);
                sum[i] += a >= b ? -1 : 1;
                if (Math.Max(a, b) < 0.9 * weight[i] / ((double)w[i] * h[i])) weight[i] = 0;
            }

            var column = Enumerable.Range(0, n).Where(i => weight[i] > 0).OrderByDescending(i => (long)w[i] * h[i]).ToList();
            Pack(w, h, gap, out _, out _, out int pw, out int ph);
            for (; column.Count > 0; column.RemoveAt(column.Count - 1)) // 大きくなりすぎるなら、小さいものから外す
            {
                int A = column.Max(i => sum[i] + 2 * Math.Max(0, w[i] - 1 - sum[i])); // そろえた対称線 (画素 x の相手 = A − x)。どれも 0〜A に入る
                int y = 0;
                foreach (int i in column)
                {
                    xs[i] = (A - sum[i]) / 2;
                    ys[i] = y;
                    y += h[i] + gap;
                }

                (W, H) = (A + 1, y - gap);
                var rest = Enumerable.Range(0, n).Where(i => !column.Contains(i)).ToArray();
                if (rest.Length > 0)
                {
                    Pack(rest.Select(i => w[i]).ToArray(), rest.Select(i => h[i]).ToArray(), gap, out var rx, out var ry, out int rw, out int rh);
                    for (int j = 0; j < rest.Length; j++) (xs[rest[j]], ys[rest[j]]) = (W + gap + rx[j], ry[j]);
                    (W, H) = (W + gap + rw, Math.Max(H, rh));
                }

                mirrorWidth = A + 1;
                if (W <= 16384 && H <= 16384 && (long)W * H <= 2L * pw * ph) return true;
            }

            return false;
        }

        /// <summary>高い順に棚に並べる。幅の候補から、面積が一番小さくなるものを選ぶ (ダイシングするので透明な所は容量にほぼ影響しない)。</summary>
        static void Pack(int[] w, int[] h, int gap, out int[] xs, out int[] ys, out int W, out int H)
        {
            int n = w.Length;
            var order = Enumerable.Range(0, n).OrderByDescending(i => h[i]).ThenByDescending(i => w[i]).ToArray();
            double side = Math.Sqrt(Enumerable.Range(0, n).Sum(i => (double)(w[i] + gap) * (h[i] + gap)));
            xs = ys = null;
            W = H = 0;
            double best = double.MaxValue;
            foreach (double f in new[] { 1.0, 1.15, 1.3, 1.5, 1.75, 2.0 })
            {
                int limit = Math.Max(w.Max(), (int)(side * f));
                int[] px = new int[n], py = new int[n];
                int x = 0, y = 0, row = 0, mw = 0;
                foreach (int i in order)
                {
                    if (x > 0 && x + w[i] > limit)
                    {
                        x = 0;
                        y += row + gap;
                        row = 0;
                    }

                    px[i] = x;
                    py[i] = y;
                    x += w[i] + gap;
                    mw = Math.Max(mw, x - gap);
                    row = Math.Max(row, h[i]);
                }

                int mh = y + row;
                double cost = (double)mw * mh * (1 + 0.1 * Math.Max(mw, mh) / Math.Min(mw, mh));
                if (cost >= best) continue;
                best = cost;
                (xs, ys, W, H) = (px, py, mw, mh);
            }

            if (W > 16384 || H > 16384) throw new InvalidOperationException(SVCLoc.T($"サブアセットをまとめた画像が大きすぎます ({W}x{H})", $"The combined image of the sub-assets is too large ({W}x{H})"));
        }

        /// <summary>サブアセット n の範囲 (切り取った範囲の画素座標)。</summary>
        internal static Rect WorkRect(SvcSetData d, int n)
        {
            var p = d.parts[n];
            float rx = d.report.sourceWidth / (float)Mathf.Max(1, d.partsWidth), ry = d.report.sourceHeight / (float)Mathf.Max(1, d.partsHeight);
            var ir = d.report.indexRect;
            return new Rect(p.x * rx - ir.x, p.y * ry - ir.y, p.w * rx, p.h * ry);
        }

        /// <summary>自動調整の見積もりなど、ビルドの前に絵を調べるときの「色違い画像」(サブアセットに分けるなら、まとめたもの)。</summary>
        internal static T WithEffective<T>(IList<Texture2D> sources, SpriteVariantBuildSettings settings, Func<IList<Texture2D>, T> f)
        {
            if (string.IsNullOrEmpty(settings.subAssetPattern) || sources.Any(s => s == null)) return f(sources);
            var c = Compose(sources, sources.Select(AssetDatabase.GetAssetPath).ToList(), settings, null);
            try
            {
                return f(c.textures);
            }
            finally
            {
                c.Dispose();
            }
        }
    }
}
