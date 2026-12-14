using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 開発用: .svcset の設定に上書き (JSON) をいくつか当てて作り直し、容量 (圧縮前・LZ4 後) と PSNR を比べる。
    /// <para>
    /// Temp/svc_compare.txt の各行: <c>base {json}</c> = どの作り方にも当てる上書き、<c>opt {json}</c> = 比べる作り方 (最初の作り方が基準。
    /// opt が無ければ base だけの 1 つ)、<c>src フォルダ|名前</c> = 画像のフォルダから既定の設定で .svcset を作って対象にする、それ以外 = .svcset のパス。
    /// 結果は Temp/svc_compare_out.md と CompareFolder/compare.md。Temp/svc_compare.go があればコンパイル後に自動で比べる。
    /// </para>
    /// </summary>
    [InitializeOnLoad]
    static class SVCCompareTool
    {
        public const string CompareFolder = "Assets/_SpriteVariantCompressorCompare";

        /// <summary>LZ4 で圧縮したときの Sprite のデータの縮み方の目安 (頂点・三角形)。</summary>
        const double Lz4SpriteRatio = 0.55;

        static SVCCompareTool()
        {
            EditorApplication.delayCall += () =>
            {
                if (!File.Exists("Temp/svc_compare.go")) return;
                File.Delete("Temp/svc_compare.go");
                Run();
            };
        }

        sealed class Row
        {
            public string name, kind, error;
            public long indexBytes, indexLz4, spriteBytes, paletteBytes;
            public int quads;
            public float psnr, seconds;
            public double Lz4Total => indexLz4 + spriteBytes * Lz4SpriteRatio + paletteBytes;
            public double RawTotal => indexBytes + spriteBytes + paletteBytes;
        }

        static bool s_running;
        static DateTime s_lastStart;

        [MenuItem("Tools/Sprite Variant Compressor Dev/Compare (Temp/svc_compare.txt)")]
        static void Run()
        {
            // 呼び出し側の待ちが切れて同じ要求がくり返し届くことがある。動いている間・終わった直後 (1 分) の要求は無視する
            if (s_running || (DateTime.Now - s_lastStart).TotalSeconds < 60 && File.Exists("Temp/svc_compare_out.md"))
            {
                Debug.Log("[SpriteVariantCompressor] compare: already running or just finished, request ignored");
                return;
            }

            s_running = true;
            s_lastStart = DateTime.Now;
            if (File.Exists("Temp/svc_compare_out.md")) File.Delete("Temp/svc_compare_out.md");
            try { RunInner(); }
            finally { s_running = false; }
        }

        static void RunInner()
        {
            string md;
            try
            {
                var lines = File.ReadAllLines("Temp/svc_compare.txt").Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#")).ToList();
                string baseJson = null;
                var opts = new List<string>();
                var paths = new List<string>();
                foreach (var l in lines)
                {
                    if (l.StartsWith("base ")) baseJson = l.Substring(5).Trim();
                    else if (l.StartsWith("opt ")) opts.Add(l.Substring(4).Trim());
                    else if (l.StartsWith("src ")) paths.Add(FromFolder(l.Substring(4).Trim()));
                    else paths.Add(l);
                }

                if (opts.Count == 0) opts.Add("{}");
                md = Compare(paths, baseJson, opts);
            }
            catch (Exception e)
            {
                md = e.ToString();
            }

            File.WriteAllText("Temp/svc_compare_out.md", md);
            Debug.Log("[SpriteVariantCompressor] compare: Temp/svc_compare_out.md");
        }

        /// <summary>画像のフォルダ (PNG) から既定の設定で .svcset を作る (前に作ってあればそれを使う)。</summary>
        static string FromFolder(string arg)
        {
            var a = arg.Split('|');
            string folder = a[0], nm = a.Length > 1 ? a[1] : Path.GetFileName(a[0]);
            string outP = $"{CompareFolder}/src_{nm}.svcset";
            if (File.Exists(outP)) return outP;
            var imgs = Directory.GetFiles(folder, "*.png").Select(x => x.Replace('\\', '/')).OrderBy(x => x).ToList();
            EnsureFolder(CompareFolder);
            SpriteVariantBuilder.Build(new SpriteVariantBuilder.BuildRequest { sourcePaths = imgs, outputPath = outP, settings = new SpriteVariantBuildSettings() },
                new SpriteVariantBuilder.BuildOptions { skipIfUpToDate = false, showProgress = false, logResult = false });
            return outP;
        }

        static string Compare(IList<string> svcsetPaths, string baseJson, IList<string> opts)
        {
            var rows = new List<Row>();
            for (int i = 0; i < svcsetPaths.Count; i++)
            {
                string p = svcsetPaths[i];
                string name = Path.GetFileNameWithoutExtension(p);
                try
                {
                    for (int oi = 0; oi < opts.Count; oi++)
                    {
                        string ov = opts[oi];
                        EditorUtility.DisplayProgressBar("Sprite Variant Compressor compare", $"{name} {ov}", (i + (float)oi / opts.Count) / svcsetPaths.Count);
                        rows.Add(Measure(name, ov, oi, () => BuildWith(p, $"{CompareFolder}/{name}_{oi}.svcset", baseJson, ov)));
                    }
                }
                finally
                {
                    EditorUtility.ClearProgressBar();
                }
            }

            string md = Table(rows, baseJson, opts);
            EnsureFolder(CompareFolder);
            File.WriteAllText($"{CompareFolder}/compare.md", md);
            AssetDatabase.ImportAsset($"{CompareFolder}/compare.md");
            return md;
        }

        static SpriteVariantBuilder.Result BuildWith(string svcsetPath, string outputPath, string baseJson, string ov)
        {
            var d = SvcSetFile.ReadHeaderOnly(svcsetPath);
            var s = d.settings.Clone();
            s.autoTune = false;
            if (!string.IsNullOrEmpty(baseJson)) JsonUtility.FromJsonOverwrite(baseJson, s);
            if (!string.IsNullOrEmpty(ov)) JsonUtility.FromJsonOverwrite(ov, s);
            EnsureFolder(Path.GetDirectoryName(outputPath)?.Replace('\\', '/'));
            BuildCache.Clear();
            return SpriteVariantBuilder.Build(new SpriteVariantBuilder.BuildRequest
            {
                sourcePaths = d.sourcePaths, outputPath = outputPath, settings = s, variantNames = d.variantNames,
            }, new SpriteVariantBuilder.BuildOptions { skipIfUpToDate = false, showProgress = false, logResult = false, throwOnError = false });
        }

        static Row Measure(string name, string kind, int index, Func<SpriteVariantBuilder.Result> build)
        {
            var row = new Row { name = name, kind = kind };
            var t0 = DateTime.Now;
            var res = build();
            row.seconds = (float)(DateTime.Now - t0).TotalSeconds;
            if (res?.log != null)
            {
                EnsureFolder(CompareFolder);
                File.WriteAllText($"{CompareFolder}/{name}_{index}.log.txt", kind + "\n" + res.log);
            }

            if (res == null || !res.Succeeded || res.data == null)
            {
                row.error = res?.error?.Message ?? "failed";
                return row;
            }

            var r = res.data.report;
            row.indexBytes = r.indexBytes;
            row.indexLz4 = r.lz4AfterRdo > 0 ? r.lz4AfterRdo : r.indexBytes; // 単色ブロック・RDO の後 (書き出すもの)
            row.spriteBytes = r.spriteBytes;
            row.paletteBytes = r.paletteBytes;
            row.quads = r.indexQuads;
            row.psnr = r.psnr != null && r.psnr.Length > 0 ? r.psnr.Average() : 0;
            return row;
        }

        static string Table(List<Row> rows, string baseJson, IList<string> opts)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# 比較 ({DateTime.Now:yyyy-MM-dd HH:mm})");
            sb.AppendLine();
            sb.AppendLine($"共通の上書き: {baseJson ?? "なし"}。基準 = {opts[0]}");
            sb.AppendLine();
            sb.AppendLine("LZ4 後の合計 = インデックスの ASTC を LZ4 で圧縮した大きさ + Sprite × 0.55 (目安) + パレット");
            sb.AppendLine();
            sb.AppendLine("| 画像 | 作り方 | インデックス | インデックス (LZ4) | Sprite | 四角形 | 圧縮前の合計 | LZ4 後の合計 | 画質 (dB) | 時間 |");
            sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|");
            foreach (var r in rows)
            {
                if (r.error != null)
                {
                    sb.AppendLine($"| {r.name} | {r.kind} | エラー: {r.error} | | | | | | | |");
                    continue;
                }

                var cur = rows.FirstOrDefault(x => x.name == r.name && x.kind == opts[0] && x.error == null);
                bool isBase = r.kind == opts[0];
                string diff = !isBase && cur != null ? $" ({(r.Lz4Total / Math.Max(1, cur.Lz4Total) - 1) * 100:+0.0;-0.0} %)" : "";
                string diffRaw = !isBase && cur != null ? $" ({(r.RawTotal / Math.Max(1, cur.RawTotal) - 1) * 100:+0.0;-0.0} %)" : "";
                string dPsnr = !isBase && cur != null ? $" ({r.psnr - cur.psnr:+0.00;-0.00})" : "";
                sb.AppendLine($"| {r.name} | {r.kind} | {r.indexBytes:N0} | {r.indexLz4:N0} | {r.spriteBytes:N0} | {r.quads} | {r.RawTotal:N0}{diffRaw} | {r.Lz4Total:N0}{diff} | {r.psnr:0.00}{dPsnr} | {r.seconds:0}s |");
            }

            var okC = rows.Where(r => r.kind == opts[0] && r.error == null).ToList();
            sb.AppendLine();
            foreach (string kind in opts.Skip(1))
            {
                var okN = rows.Where(r => r.kind == kind && r.error == null && okC.Any(c => c.name == r.name)).ToList();
                if (okN.Count == 0) continue;
                var cs = okC.Where(x => okN.Any(n => n.name == x.name)).ToList();
                double c = cs.Sum(x => x.Lz4Total), n2 = okN.Sum(x => x.Lz4Total), cr = cs.Sum(x => x.RawTotal), nr = okN.Sum(x => x.RawTotal);
                double dp = okN.Average(x => x.psnr) - cs.Average(x => x.psnr);
                sb.AppendLine($"- {kind}: LZ4 後 {(n2 / Math.Max(1, c) - 1) * 100:+0.0;-0.0} %・圧縮前 {(nr / Math.Max(1, cr) - 1) * 100:+0.0;-0.0} %・PSNR の平均 {dp:+0.00;-0.00} dB");
            }

            return sb.ToString();
        }

        static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
