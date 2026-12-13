using System.IO;
using System.Linq;
using UnityEditor;

namespace SpriteVariantCompressorNext.Editor
{
    [InitializeOnLoad]
    static class SVCNextTempCompare
    {
        // Temp/next_compare.go があれば、コンパイル後に自動で比べる (エージェントが MCP なしで回すため)
        static SVCNextTempCompare()
        {
            EditorApplication.delayCall += () =>
            {
                if (!File.Exists("Temp/next_compare.go")) return;
                File.Delete("Temp/next_compare.go");
                Run();
            };
        }

        [MenuItem("Tools/SVC Temp/Next Compare")]
        static void Run()
        {
            if (File.Exists("Temp/next_compare_out.md")) File.Delete("Temp/next_compare_out.md");
            var lines = File.ReadAllLines("Temp/next_compare.txt").Where(l => l.Trim().Length > 0).ToList();
            var opts = new System.Collections.Generic.List<NextPlanner.Options>();
            var paths = new System.Collections.Generic.List<string>();
            var cur = new System.Collections.Generic.List<string>();
            foreach (var l in lines)
            {
                if (l.StartsWith("src "))
                {
                    // 画像のフォルダから既定の設定で .svcset を作って比べる対象にする
                    var a = l.Substring(4).Trim().Split('|');
                    string folder = a[0], nm = a[1];
                    var imgs = Directory.GetFiles(folder, "*.png").Select(x => x.Replace('\\', '/')).OrderBy(x => x).ToList();
                    string outP = $"{NextBuild.CompareFolder}/src_{nm}.svcset";
                    if (!File.Exists(outP))
                    {
                        NextBuild.EnsureFolder(NextBuild.CompareFolder);
                        SpriteVariantCompressor.Editor.SpriteVariantBuilder.Build(new SpriteVariantCompressor.Editor.SpriteVariantBuilder.BuildRequest
                        {
                            sourcePaths = imgs, outputPath = outP, settings = new SpriteVariantCompressor.Editor.SpriteVariantBuildSettings(),
                        }, new SpriteVariantCompressor.Editor.SpriteVariantBuilder.BuildOptions { skipIfUpToDate = false, showProgress = false, logResult = false });
                    }

                    paths.Add(outP);
                    continue;
                }

                if (l.StartsWith("cur "))
                {
                    cur.Add(l.Substring(4).Trim());
                    continue;
                }

                if (l.StartsWith("opt "))
                {
                    var opt = NextPlanner.Options.FromSettings();
                    opts.Add(opt);
                    foreach (var kv in l.Substring(4).Split(' '))
                    {
                        var p = kv.Split('=');
                        if (p[0] == "q") opt.quality = float.Parse(p[1]);
                        if (p[0] == "loose") opt.mirrorLoose = float.Parse(p[1]);
                        if (p[0] == "max") opt.maxFactor = float.Parse(p[1]);
                        if (p[0] == "lz4") opt.lz4Aware = p[1] == "1";
                        if (p[0] == "vram") opt.vramWeight = float.Parse(p[1]);
                        if (p[0] == "mag")
                        {
                            opt.magnify = float.Parse(p[1]) > 0;
                            opt.magnifyLambda = float.Parse(p[1]);
                        }
                    }
                    continue;
                }
                paths.Add(l.Trim());
            }
            string md;
            try { md = NextBuild.Compare(paths, opts, cur); }
            catch (System.Exception e) { md = e.ToString(); }
            File.WriteAllText("Temp/next_compare_out.md", md);
            UnityEngine.Debug.Log("SVC Temp: Temp/next_compare_out.md");
        }
    }
}
