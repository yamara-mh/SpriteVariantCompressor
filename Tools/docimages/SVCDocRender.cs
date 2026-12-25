// ドキュメントの比較画像を作るためのエディタ用スクリプト (Assets/…/Editor に一時的に置いて使う)。
// SVCDocRender.Run("項目名", "元画像のフォルダ", "名前=上書きJSON;名前=上書きJSON", 拡大率)
// 設定ごとに作り (ファイルは書かない)、SVCDocOut/<項目名>/ に描画結果・区画のマップ・容量と画質を書く。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using SpriteVariantCompressor.Editor;
using UnityEditor;
using UnityEngine;

public static class SVCDocRender
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    static readonly Type Render = typeof(SpriteVariantBuilder).Assembly.GetType("SpriteVariantCompressor.Editor.SVCRender");
    static readonly Type Agent = typeof(SpriteVariantAgent);

    public static string Run(string item, string folder, string configs, int scale = 1)
    {
        var paths = AssetDatabase.FindAssets("t:Texture2D", new[] { folder })
            .Select(AssetDatabase.GUIDToAssetPath).Where(p => Path.GetDirectoryName(p).Replace('\\', '/') == folder).OrderBy(p => p, StringComparer.Ordinal).ToList();
        var tex = paths.Select(AssetDatabase.LoadAssetAtPath<Texture2D>).ToList();
        var names = paths.Select(Path.GetFileNameWithoutExtension).ToList();
        string dir = Path.Combine("SVCDocOut", item);
        Directory.CreateDirectory(dir);
        var info = new StringBuilder();
        foreach (var cfg in configs.Split(';'))
        {
            int eq = cfg.IndexOf('=');
            string label = cfg.Substring(0, eq), json = cfg.Substring(eq + 1);
            var s = new SpriteVariantBuildSettings();
            if (json.Length > 2) JsonUtility.FromJsonOverwrite(json, s);
            if (json.Contains("\"filterMode\"") && s.filterMode != SVCFilter.Bilinear) s.ApplyFilterDefaults(SVCFilter.Bilinear, s.filterMode);
            if (json.Contains("\"originalFidelity\"")) s.ApplyOriginalFidelity();
            if (s.autoTune)
            {
                // 自動調整: 試して選んだ設定で作る (BuildData は自動調整をしない)
                var tune = SpriteVariantAutoTuner.Tune(tex, paths, s, names);
                File.WriteAllLines(Path.Combine(dir, $"{label}_tune.txt"), tune.Summary());
                s = tune.best;
                s.autoTune = false;
            }
            if (Environment.GetEnvironmentVariable("SVCDOC_NOCACHE") == "1")
                typeof(SpriteVariantBuilder).Assembly.GetType("SpriteVariantCompressor.Editor.BuildCache").GetMethod("Clear").Invoke(null, null);
            var t0 = DateTime.Now;
            var d = SpriteVariantBuilder.BuildData(tex, paths, s, names, out var buildLog);
            double sec = (DateTime.Now - t0).TotalSeconds;
            var blocks = Agent.GetMethod("Blocks", Any).Invoke(null, new object[] { d });
            for (int k = 0; k < tex.Count; k++)
            {
                var a = new object[] { d, k, scale, 0, 0, false };
                var px = (Color32[])Render.GetMethod("RenderVariant", Any).Invoke(null, a);
                Write(Path.Combine(dir, $"{label}_{k}_render.png"), px, (int)a[3], (int)a[4]);
                var b = new object[] { paths[k], 0, 0 };
                var src = (Color32[])Agent.GetMethod("ReadSource", Any).Invoke(null, b);
                int sw = (int)b[1], sh = (int)b[2];
                var map = (Color32[])Agent.GetMethod("MapImage", Any).Invoke(null, new object[] { d, blocks, src, sw, sh, k });
                Write(Path.Combine(dir, $"{label}_{k}_map.png"), map, sw, sh);
                if (cfg == configs.Split(';')[0]) Write(Path.Combine(dir, $"src_{k}.png"), src, sw, sh);
            }
            File.WriteAllText(Path.Combine(dir, $"{label}_log.txt"), buildLog?.ToString() ?? "");
            var r = d.report;
            info.AppendLine($"{label}\ttotal={r.TotalBytes}\tdist={r.DistributionTotal}\tindex={r.indexBytes}\tpalette={r.paletteBytes}\tbaseline={r.BaselineTotal}\tmetric={r.metric}\t" +
                $"q={string.Join(",", r.psnr.Select(v => v.ToString("F2")))}\tbase={string.Join(",", r.baselinePsnr.Select(v => v.ToString("F2")))}\tsec={sec:F1}");
        }
        File.AppendAllText(Path.Combine(dir, "info.tsv"), info.ToString());
        return info.ToString();
    }

    /// <summary>
    /// items.tsv (プロジェクトの直下に置く) の項目を順に作る。作り終えた項目 (info.tsv がある) は飛ばす。
    /// バッチモード: Unity -batchmode -projectPath … -executeMethod SVCDocRender.RunAll -quit
    /// </summary>
    public static void RunAll()
    {
        foreach (var line in File.ReadAllLines("items.tsv"))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var c = line.Split('\t');
            if (File.Exists(Path.Combine("SVCDocOut", c[0], "info.tsv"))) continue;
            var cfg = c[3].Split(';').Select((x, i) => "c" + i + "=" + x.Substring(x.IndexOf('=') + 1));
            var t0 = DateTime.Now;
            try { Run(c[0], "Assets/_SVCDoc/" + c[1], string.Join(";", cfg), int.Parse(c[2])); }
            catch (Exception e) { Debug.LogError("SVCDOC " + c[0] + " failed: " + e); continue; }
            Debug.Log($"SVCDOC {c[0]} {(DateTime.Now - t0).TotalSeconds:F0}s");
        }
    }

    static void Write(string path, Color32[] px, int w, int h)
    {
        var t = new Texture2D(w, h, TextureFormat.RGBA32, false);
        t.SetPixels32(px);
        File.WriteAllBytes(path, t.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(t);
    }
}
