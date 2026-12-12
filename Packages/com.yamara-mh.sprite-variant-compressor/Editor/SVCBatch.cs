using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 正規表現でまとめて作る: フォルダの中の画像を、正規表現で「一緒に作る組」に分け、組ごとに .svcset を作る。
    /// <para>
    /// pattern: 画像のパス (Assets/… の形) に当てる正規表現。当たらない画像は使わない。組の名前は、名前付きグループ set があればその値、
    /// 無ければ 1 番目のグループ、それも無ければ当たった文字列全体。同じ組の画像は、パスの順に色違い 0, 1, 2… になる。
    /// </para>
    /// <para>
    /// output: 保存先 (.svcset のパス。拡張子は省ける)。{dir} = 組の先頭の画像のフォルダ、{set} = 組の名前。
    /// 正規表現の置換 ($1・${name}) も使える (組の先頭の画像に当てた結果)。例: "{dir}/{set}"、"Assets/Out/${chara}/${chara}_${part}"
    /// </para>
    /// </summary>
    public static class SVCBatch
    {
        [Serializable]
        public sealed class Group
        {
            public string set;
            public string output;
            public string[] images;
        }

        /// <summary>組に分ける (作らない)。</summary>
        public static List<Group> Plan(string folder, string pattern, string output, bool recursive = true)
        {
            folder = string.IsNullOrWhiteSpace(folder) ? "Assets" : folder.Trim().TrimEnd('/', '\\').Replace('\\', '/');
            if (!AssetDatabase.IsValidFolder(folder)) throw new ArgumentException(SVCLoc.T("フォルダがありません: ", "Folder not found: ") + folder);
            var re = new Regex(pattern, RegexOptions.CultureInvariant);
            if (string.IsNullOrWhiteSpace(output)) output = "{dir}/{set}";
            var paths = AssetDatabase.FindAssets("t:Texture2D", new[] { folder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => recursive || string.Equals(Path.GetDirectoryName(p)?.Replace('\\', '/'), folder, StringComparison.OrdinalIgnoreCase))
                .Distinct()
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();
            var groups = new Dictionary<string, (List<string> paths, Match first)>();
            var order = new List<string>();
            foreach (var p in paths)
            {
                var m = re.Match(p);
                if (!m.Success) continue;
                var g = m.Groups["set"];
                string key = g.Success ? g.Value : m.Groups.Count > 1 && m.Groups[1].Success ? m.Groups[1].Value : m.Value;
                if (!groups.TryGetValue(key, out var e))
                {
                    e = (new List<string>(), m);
                    groups[key] = e;
                    order.Add(key);
                }

                e.paths.Add(p);
            }

            var res = new List<Group>();
            foreach (var key in order)
            {
                var (ps, m) = groups[key];
                string dir = Path.GetDirectoryName(ps[0])?.Replace('\\', '/');
                string o = output.Replace("{dir}", dir).Replace("{set}", key);
                o = m.Result(o).Replace('\\', '/');
                if (!o.EndsWith("." + SvcSetFile.Extension, StringComparison.OrdinalIgnoreCase)) o += "." + SvcSetFile.Extension;
                res.Add(new Group { set = key, output = o, images = ps.ToArray() });
            }

            return res;
        }

        /// <summary>組ごとに作る。保存先のフォルダが無ければ作る。</summary>
        public static List<SpriteVariantBuilder.Result> Build(IList<Group> groups, SpriteVariantBuildSettings settings, bool skipIfUpToDate = true, bool showProgress = true)
        {
            var reqs = new List<SpriteVariantBuilder.BuildRequest>();
            foreach (var g in groups)
            {
                if (g.images == null || g.images.Length == 0) continue;
                EnsureFolder(Path.GetDirectoryName(g.output)?.Replace('\\', '/'));
                reqs.Add(new SpriteVariantBuilder.BuildRequest
                {
                    sourcePaths = g.images,
                    outputPath = g.output,
                    settings = settings.Clone(),
                    variantNames = g.images.Select(Path.GetFileNameWithoutExtension).ToArray(),
                });
            }

            return SpriteVariantBuilder.BuildMany(reqs, new SpriteVariantBuilder.BuildOptions
            {
                skipIfUpToDate = skipIfUpToDate,
                showProgress = showProgress,
                logResult = false,
            });
        }

        /// <summary>Assets の中のフォルダを (途中も含めて) 作る。</summary>
        public static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
