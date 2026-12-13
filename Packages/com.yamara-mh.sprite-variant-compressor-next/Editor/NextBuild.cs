using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SpriteVariantCompressor.Editor;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressorNext.Editor
{
    /// <summary>
    /// Sprite Variant Compressor Next でビルドする・今の Sprite Variant Compressor と比べる (エディターのメニュー・エージェント向け API)。
    /// </summary>
    public static class NextBuild
    {
        public const string CompareFolder = "Assets/_SpriteVariantCompressorNextCompare";

        /// <summary>LZ4 で圧縮したときの Sprite のデータの縮み方の目安 (頂点・三角形)。</summary>
        const double Lz4SpriteRatio = 0.55;

        /// <summary>.svcset のビルド設定・元画像で、並べ方だけ Next にして作る。</summary>
        internal static SpriteVariantBuilder.Result BuildNext(string svcsetPath, string outputPath, RdLayoutPlanner.Options opt = null, bool showProgress = true)
        {
            opt ??= NextSettings.ToOptions();
            var d = SvcSetFile.ReadHeaderOnly(svcsetPath);
            var s = d.settings.Clone();
            s.autoTune = false;
            // 並べ方は Sprite Variant Compressor 本体の「容量と画質の損得で並べる」(拡大記録の 2 回のビルドも本体が行う)。設定はこちらの値で上書き
            s.layoutMethod = SVCLayoutMethod.RateDistortion;
            s.layoutDeltaE = opt.quality;
            s.magnifyFactor = opt.magnifyFactor;
            s.magnifyLambda = opt.magnifyLambda;
            s.magnifyComplexAreas = opt.magnify;
            RdLayoutPlanner.OptionsOverride = opt;
            try
            {
                return Build(d, s, outputPath, showProgress);
            }
            finally
            {
                RdLayoutPlanner.OptionsOverride = null;
            }
        }

        /// <summary>今の Sprite Variant Compressor で (同じ設定・自動調整なしで) 作る。</summary>
        public static SpriteVariantBuilder.Result BuildCurrent(string svcsetPath, string outputPath, bool showProgress = true, string overridesJson = null)
        {
            var d = SvcSetFile.ReadHeaderOnly(svcsetPath);
            var s = d.settings.Clone();
            s.autoTune = false;
            if (!string.IsNullOrEmpty(overridesJson)) JsonUtility.FromJsonOverwrite(overridesJson, s);
            SpriteVariantBuilder.ExternalLayoutPlanner = null;
            return Build(d, s, outputPath, showProgress);
        }

        static SpriteVariantBuilder.Result Build(SvcSetData d, SpriteVariantBuildSettings s, string outputPath, bool showProgress)
        {
            EnsureFolder(Path.GetDirectoryName(outputPath)?.Replace('\\', '/'));
            BuildCache.Clear();
            return SpriteVariantBuilder.Build(new SpriteVariantBuilder.BuildRequest
            {
                sourcePaths = d.sourcePaths, outputPath = outputPath, settings = s, variantNames = d.variantNames,
            }, new SpriteVariantBuilder.BuildOptions { skipIfUpToDate = false, showProgress = showProgress, logResult = false, throwOnError = false });
        }

        public sealed class Row
        {
            public string name, kind, error;
            public long indexBytes, indexLz4, spriteBytes, paletteBytes;
            public int quads;
            public float psnr, seconds;
            public double Lz4Total => indexLz4 + spriteBytes * Lz4SpriteRatio + paletteBytes;
            public double RawTotal => indexBytes + spriteBytes + paletteBytes;
        }

        /// <summary>
        /// .svcset ごとに、今の Sprite Variant Compressor と Next の両方で作り直して比べる。結果は CompareFolder に作り、表 (Markdown) を返す
        /// (compare.md にも書く)。
        /// </summary>
        internal static string Compare(IList<string> svcsetPaths, RdLayoutPlanner.Options opt = null) =>
            Compare(svcsetPaths, new[] { opt ?? NextSettings.ToOptions() });

        /// <summary>Next の設定をいくつか試して比べる (今の方式は 1 回だけ作る)。</summary>
        internal static string Compare(IList<string> svcsetPaths, IList<RdLayoutPlanner.Options> opts, IList<string> currentOverrides = null)
        {
            var rows = new List<Row>();
            for (int i = 0; i < svcsetPaths.Count; i++)
            {
                string p = svcsetPaths[i];
                string name = Path.GetFileNameWithoutExtension(p);
                EditorUtility.DisplayProgressBar("Sprite Variant Compressor Next", $"{name} ({i + 1}/{svcsetPaths.Count})", (float)i / svcsetPaths.Count);
                try
                {
                    rows.Add(Measure(name, "current", () => BuildCurrent(p, $"{CompareFolder}/{name}_current.svcset", false)));
                    if (currentOverrides != null)
                        for (int ci = 0; ci < currentOverrides.Count; ci++)
                        {
                            string ov = currentOverrides[ci];
                            rows.Add(Measure(name, "current " + ov, () => BuildCurrent(p, $"{CompareFolder}/{name}_current{ci}.svcset", false, ov)));
                        }
                    for (int oi = 0; oi < opts.Count; oi++)
                    {
                        var o = opts[oi];
                        string label = opts.Count == 1 ? "next" : $"next ΔE{o.quality:0.#} VRAM{o.vramWeight:0.#}" + (o.magnify ? $" 拡大×{o.magnifyFactor:0.##} λ{o.magnifyLambda:0.###}" : "");
                        string suffix = opts.Count == 1 ? "next" : $"next{oi}";
                        rows.Add(Measure(name, label, () => BuildNext(p, $"{CompareFolder}/{name}_{suffix}.svcset", o, false)));
                    }
                }
                finally
                {
                    EditorUtility.ClearProgressBar();
                }
            }

            string md = Table(rows, opts[0]);
            EnsureFolder(CompareFolder);
            File.WriteAllText($"{CompareFolder}/compare.md", md);
            AssetDatabase.ImportAsset($"{CompareFolder}/compare.md");
            return md;
        }

        static Row Measure(string name, string kind, Func<SpriteVariantBuilder.Result> build)
        {
            var row = new Row { name = name, kind = kind };
            var t0 = DateTime.Now;
            var res = build();
            row.seconds = (float)(DateTime.Now - t0).TotalSeconds;
            // ビルドの記録 (並べ方の内訳など) を比べる用に残す
            if (res?.log != null)
            {
                EnsureFolder(CompareFolder);
                File.WriteAllText($"{CompareFolder}/{name} {kind.Replace('"', '\'').Replace(':', '=').Replace('{', '(').Replace('}', ')')}.log.txt", res.log.ToString());
            }
            if (res == null || !res.Succeeded || res.data == null)
            {
                row.error = res?.error?.Message ?? "failed";
                return row;
            }

            var r = res.data.report;
            row.indexBytes = r.indexBytes;
            row.indexLz4 = r.lz4BeforeRdo > 0 ? r.lz4BeforeRdo : r.indexBytes;
            row.spriteBytes = r.spriteBytes;
            row.paletteBytes = r.paletteBytes;
            row.quads = r.indexQuads;
            row.psnr = r.psnr != null && r.psnr.Length > 0 ? r.psnr.Average() : 0;
            return row;
        }

        static string Table(List<Row> rows, RdLayoutPlanner.Options opt)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# Sprite Variant Compressor Next との比較 ({DateTime.Now:yyyy-MM-dd HH:mm})");
            sb.AppendLine();
            sb.AppendLine($"Next の設定: 画質の目安 ΔE {opt.quality:0.#}・拡大 {(opt.magnify ? $"×{opt.magnifyFactor:0.##} (基準 {opt.magnifyLambda:0.###})" : "なし")}・メモリの重み {opt.vramWeight:0.#}");
            sb.AppendLine();
            sb.AppendLine("LZ4 後の合計 = インデックスの ASTC を LZ4 で圧縮した大きさ + Sprite × 0.55 (目安) + パレット");
            sb.AppendLine();
            sb.AppendLine("| 画像 | 方式 | インデックス | インデックス (LZ4) | Sprite | 四角形 | 圧縮前の合計 | LZ4 後の合計 | PSNR | 時間 |");
            sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|");
            foreach (var r in rows)
            {
                if (r.error != null)
                {
                    sb.AppendLine($"| {r.name} | {r.kind} | エラー: {r.error} | | | | | | | |");
                    continue;
                }

                var cur = rows.FirstOrDefault(x => x.name == r.name && x.kind == "current" && x.error == null);
                string diff = r.kind != "current" && cur != null ? $" ({(r.Lz4Total / Math.Max(1, cur.Lz4Total) - 1) * 100:+0.0;-0.0} %)" : "";
                string diffRaw = r.kind != "current" && cur != null ? $" ({(r.RawTotal / Math.Max(1, cur.RawTotal) - 1) * 100:+0.0;-0.0} %)" : "";
                string dPsnr = r.kind != "current" && cur != null ? $" ({r.psnr - cur.psnr:+0.00;-0.00})" : "";
                sb.AppendLine($"| {r.name} | {r.kind} | {r.indexBytes:N0} | {r.indexLz4:N0} | {r.spriteBytes:N0} | {r.quads} | {r.RawTotal:N0}{diffRaw} | {r.Lz4Total:N0}{diff} | {r.psnr:0.00}{dPsnr} | {r.seconds:0}s |");
            }

            var okC = rows.Where(r => r.kind == "current" && r.error == null).ToList();
            sb.AppendLine();
            foreach (string kind in rows.Where(r => r.kind != "current").Select(r => r.kind).Distinct())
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

        public static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }

        // ---------------------------------------------------------------- メニュー

        static string[] SelectedSvcsets() => Selection.assetGUIDs.Select(AssetDatabase.GUIDToAssetPath)
            .Where(p => p.EndsWith(".svcset", StringComparison.OrdinalIgnoreCase) && !p.StartsWith(CompareFolder)).ToArray();

        [MenuItem("Assets/Sprite Variant Compressor Next/Build Next Version", true)]
        [MenuItem("Assets/Sprite Variant Compressor Next/Compare With Current", true)]
        static bool ValidateSelection() => SelectedSvcsets().Length > 0;

        [MenuItem("Assets/Sprite Variant Compressor Next/Build Next Version")]
        static void MenuBuildNext()
        {
            foreach (string p in SelectedSvcsets())
            {
                string outPath = $"{Path.GetDirectoryName(p)?.Replace('\\', '/')}/{Path.GetFileNameWithoutExtension(p)}_next.svcset";
                var res = BuildNext(p, outPath);
                if (res != null && res.Succeeded) Debug.Log($"Sprite Variant Compressor Next: {outPath}\n{res.log}");
                else Debug.LogError($"Sprite Variant Compressor Next: {p}: {res?.error}");
            }
        }

        [MenuItem("Assets/Sprite Variant Compressor Next/Compare With Current")]
        static void MenuCompare()
        {
            string md = Compare(SelectedSvcsets());
            Debug.Log(md);
            NextWindow.ShowReport(md);
        }
    }
}
