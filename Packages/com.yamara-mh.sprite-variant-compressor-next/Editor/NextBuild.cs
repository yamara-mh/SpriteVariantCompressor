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
        public static SpriteVariantBuilder.Result BuildNext(string svcsetPath, string outputPath, NextPlanner.Options opt = null, bool showProgress = true)
        {
            opt ??= NextPlanner.Options.FromSettings();
            var d = SvcSetFile.ReadHeaderOnly(svcsetPath);
            var s = d.settings.Clone();
            s.autoTune = false;
            SpriteVariantBuilder.ExternalLayoutPlanner = req => NextPlanner.Plan(req, opt);
            try
            {
                if (!opt.magnify) return Build(d, s, outputPath, showProgress);

                // 拡大記録: 1) 拡大なしで作って描き、ブロックごとの誤差を測る、2) 誤差の減りの見積もり ÷ 増える容量が基準以上のブロックを拡大して作る
                var fb = new NextPlanner.Feedback { lambda = opt.magnifyLambda };
                NextPlanner.CurrentFeedback = fb;
                var r0 = Build(d, s, outputPath, showProgress);
                if (r0 == null || !r0.Succeeded || r0.data == null) return r0;
                fb.grid = fb.chosen;
                fb.recNone = RenderWork(r0.data);
                return Build(d, s, outputPath, showProgress);
            }
            finally
            {
                SpriteVariantBuilder.ExternalLayoutPlanner = null;
                NextPlanner.CurrentFeedback = null;
            }
        }

        /// <summary>作った .svcset を、色違いごとに作業用の画像の座標で描く (シェーダーと同じ計算)。</summary>
        static Color32[][] RenderWork(SvcSetData data)
        {
            var r = data.report;
            var ir = r.indexRect;
            int K = data.VariantCount;
            var res = new Color32[K][];
            for (int k = 0; k < K; k++)
            {
                var img = SVCInspectorGUI.RenderVariant(data, k, 1, out int W, out int H);
                if (img == null) continue;
                int ox = r.alignOffsets != null && r.alignOffsets.Length >= k * 2 + 2 ? r.alignOffsets[k * 2] : 0;
                int oy = r.alignOffsets != null && r.alignOffsets.Length >= k * 2 + 2 ? r.alignOffsets[k * 2 + 1] : 0;
                var wk = new Color32[ir.width * ir.height];
                for (int wy = 0; wy < ir.height; wy++)
                    for (int wx = 0; wx < ir.width; wx++)
                    {
                        // 作業用の画像の画素 (wx, wy) = 元画像の (wx − ox + ir.x, wy − oy + ir.y)
                        int x = wx - ox + ir.x, y = wy - oy + ir.y;
                        if (x < 0 || y < 0 || x >= W || y >= H) continue;
                        wk[wy * ir.width + wx] = img[y * W + x];
                    }

                res[k] = wk;
            }

            return res;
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
        public static string Compare(IList<string> svcsetPaths, NextPlanner.Options opt = null) =>
            Compare(svcsetPaths, new[] { opt ?? NextPlanner.Options.FromSettings() });

        /// <summary>Next の設定をいくつか試して比べる (今の方式は 1 回だけ作る)。</summary>
        public static string Compare(IList<string> svcsetPaths, IList<NextPlanner.Options> opts, IList<string> currentOverrides = null)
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
                        string label = opts.Count == 1 ? "next" : $"next ΔE{o.quality:0.#} 対称×{o.mirrorLoose:0.#} VRAM{o.vramWeight:0.#}" + (o.magnify ? $" 拡大λ{o.magnifyLambda:0.####}" : "");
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

        static string Table(List<Row> rows, NextPlanner.Options opt)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# Sprite Variant Compressor Next との比較 ({DateTime.Now:yyyy-MM-dd HH:mm})");
            sb.AppendLine();
            sb.AppendLine($"Next の設定: 画質の目安 ΔE {opt.quality:0.#}・線対称の緩さ ×{opt.mirrorLoose:0.#}・最大 ×{opt.maxFactor:0.#}・LZ4 を考える {(opt.lz4Aware ? "オン" : "オフ")}");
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
