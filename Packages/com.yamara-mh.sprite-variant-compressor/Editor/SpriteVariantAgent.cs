using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// AI エージェント (や外部ツール) 向けの、簡潔な操作口。すべて文字列 (JSON) と画像ファイルでやりとりする。
    /// Unity MCP の execute_code などから呼ぶ想定 (メインスレッドから呼ぶこと)。使い方は Documentation~/AgentGuide.md。
    ///
    /// 座標は 2 種類:
    /// - 画像座標: 元画像の左上が原点、右・下が正 (ふつうの画像ビューアと同じ)。ExportImages の PNG もこの向き
    /// - 作業座標: 「切り取った範囲」(report.indexRect) の左下が原点、右・上が正。ブロックごとの指定 (SVCBlockEdit) はこちら
    /// Describe はブロックを両方の座標で返す。変換は ImageToWork / WorkToImage。
    /// </summary>
    public static partial class SpriteVariantAgent
    {
        // ------------------------------------------------------------------ 読む

        [Serializable]
        public sealed class BlockInfo
        {
            public int index;
            public string kind;          // "atlas" / "shared" / "shrunk" / "magnified" (共有でも縮小・拡大した元を指すことがある)
            public int x, y, w, h;       // 作業座標 (左下原点)
            public int imgX, imgY;       // 画像座標 (左上原点) の左上の角
            public float texScaleX = 1, texScaleY = 1; // テクセル / 画素 (縮小 < 1 < 拡大)
            public int orientation;      // 共有の向き (0 = そのまま。bit 2 = 左右反転してから、bit 0-1 = 90° 回転の回数)
            public int srcX = -1, srcY = -1; // 共有なら元の作業座標 (左下)
            public string variants = "all"; // 描く色違い ("all" か番号のカンマ区切り。色違い特有のブロック)
            public bool regionShare;     // 線対称の許容度 (差のマップ) で共有したブロック
        }

        [Serializable]
        public sealed class Summary
        {
            public string path;
            public string builderVersion;
            public string[] variantNames;
            public string[] sourcePaths;
            public int sourceWidth, sourceHeight;
            public RectInt indexRect;
            public int blockSize;
            public int gridOffsetX, gridOffsetY;
            public string mirror;
            public int indexBytes, paletteBytes;
            public float[] psnr;
            public float[] baselinePsnr;
            public float[] psnrEnlarged, baselinePsnrEnlarged;
            public float[] cellsBelowBaseline;
            public float uniformQuads;
            public string settingsJson;
            public BlockInfo[] blocks;
            public string[] notes;
        }

        /// <summary>
        /// セット (.svcset) の要約: 設定 (JSON)・画質・容量・ブロックの一覧 (種類・位置・共有の元)。
        /// blocks を省くと短くなる (includeBlocks = false)。
        /// </summary>
        public static string Describe(string svcsetPath, bool includeBlocks = true)
        {
            var d = SvcSetFile.ReadHeaderOnly(svcsetPath);
            var r = d.report;
            var s = new Summary
            {
                path = svcsetPath,
                builderVersion = d.builderVersion,
                variantNames = d.variantNames,
                sourcePaths = d.sourcePaths,
                sourceWidth = r.sourceWidth,
                sourceHeight = r.sourceHeight,
                indexRect = r.indexRect,
                blockSize = d.diceBlock,
                gridOffsetX = r.gridOffsetX,
                gridOffsetY = r.gridOffsetY,
                mirror = r.mirror,
                indexBytes = (int)r.indexBytes,
                paletteBytes = (int)r.paletteBytes,
                psnr = r.psnr,
                baselinePsnr = r.baselinePsnr,
                psnrEnlarged = r.psnrEnlarged,
                baselinePsnrEnlarged = r.baselinePsnrEnlarged,
                cellsBelowBaseline = r.cellsBelowBaseline,
                uniformQuads = r.uniformQuads,
                settingsJson = d.settings != null ? JsonUtility.ToJson(d.settings) : null,
                blocks = includeBlocks ? Blocks(d) : null,
                notes = string.IsNullOrEmpty(r.notes) ? null : r.notes.Split('\n').Where(l => l.Trim().Length > 0).Take(40).ToArray(),
            };
            return JsonUtility.ToJson(s, true);
        }

        static BlockInfo[] Blocks(SvcSetData d)
        {
            if (!d.IsDiced) return Array.Empty<BlockInfo>();
            var dice = SpriteVariantBuilder.DiceLayout.FromData(d);
            const int S = SpriteVariantBuilder.DiceLayout.Stride;
            var rects = d.diceRects;
            var ir = d.report.indexRect;
            var list = new List<BlockInfo>();
            for (int i = 0; i < rects.Length / S; i++)
            {
                int o = i * S, t = rects[o + 6];
                int w = rects[o + 2], h = rects[o + 3];
                if (w <= 0 || h <= 0) continue;
                int tw = SpriteVariantBuilder.DiceLayout.TexW(t, w), th = SpriteVariantBuilder.DiceLayout.TexH(t, h);
                bool shared = (t & SpriteVariantBuilder.DiceLayout.ReuseFlag) != 0;
                var b = new BlockInfo
                {
                    index = i,
                    x = d.VisibleRect(i).x, y = d.VisibleRect(i).y, w = d.VisibleRect(i).width, h = d.VisibleRect(i).height,
                    texScaleX = tw / (float)w, texScaleY = th / (float)h,
                    orientation = shared ? t & 7 : 0,
                    regionShare = (t & SpriteVariantBuilder.DiceLayout.RegionFlag) != 0,
                };
                b.kind = shared ? "shared" : tw * th < w * h ? "shrunk" : tw * th > w * h ? "magnified" : "atlas";
                var img = WorkToImage(d, b.x, b.y + b.h - 1);
                b.imgX = img.x;
                b.imgY = img.y;
                long mask = d.diceMasks != null && i < d.diceMasks.Length ? d.diceMasks[i] : 0;
                if (mask != 0) b.variants = string.Join(",", Enumerable.Range(0, d.VariantCount).Where(k => (mask >> k & 1) != 0));
                if (shared)
                {
                    int ta = dice.WorkToAtlas(b.x, b.y, FirstVariant(mask));
                    if (ta >= 0)
                    {
                        dice.AtlasToWork(ta % dice.atlasWidth, ta / dice.atlasWidth, out int sx, out int sy);
                        // 左下の角の画素が指す元の画素 (向きによっては元の区間の別の角)
                        b.srcX = sx;
                        b.srcY = sy;
                    }
                }

                list.Add(b);
            }

            return list.ToArray();
        }

        static int FirstVariant(long mask)
        {
            if (mask == 0) return 0;
            for (int k = 0; k < 63; k++)
                if ((mask >> k & 1) != 0) return k;
            return 0;
        }

        /// <summary>画像座標 (左上原点。色違い variant の元画像) → 作業座標 (左下原点)。</summary>
        public static Vector2Int ImageToWork(string svcsetPath, int x, int y, int variant = 0) => ImageToWork(SvcSetFile.ReadHeaderOnly(svcsetPath), x, y, variant);

        static Vector2Int ImageToWork(SvcSetData d, int x, int y, int variant)
        {
            var r = d.report;
            var (ox, oy) = AlignOffset(d, variant);
            return new Vector2Int(x + ox - r.indexRect.x, (r.sourceHeight - 1 - y) + oy - r.indexRect.y);
        }

        static Vector2Int WorkToImage(SvcSetData d, int x, int y, int variant = 0)
        {
            var r = d.report;
            var (ox, oy) = AlignOffset(d, variant);
            return new Vector2Int(x + r.indexRect.x - ox, r.sourceHeight - 1 - (y + r.indexRect.y - oy));
        }

        static (int, int) AlignOffset(SvcSetData d, int k)
        {
            var a = d.report.alignOffsets;
            return a != null && a.Length >= k * 2 + 2 ? (a[k * 2], a[k * 2 + 1]) : (0, 0);
        }

        // ------------------------------------------------------------------ 画像を書き出す (エージェントが見る用)

        /// <summary>
        /// 色違いごとに、outDir へ PNG を書く (画像座標の向き): 名前_original.png (元画像)、名前_rendered.png (描画結果。scale 倍)、
        /// 名前_diff.png (元画像との差 × 4 を赤で)、名前_map.png (元画像にブロックの枠: 縮小 赤・拡大 青・共有の元 緑・共有先 黄・
        /// 色違い特有 白・目安の画質を下回る区画 紫、と block 単位の薄い格子)。書いたファイルのパスを JSON で返す。
        /// variant を指定すると、その色違いだけ。
        /// </summary>
        public static string ExportImages(string svcsetPath, string outDir, int scale = 1, int variant = -1)
        {
            var d = SvcSetFile.Read(svcsetPath);
            Directory.CreateDirectory(outDir);
            var files = new List<string>();
            var blocks = Blocks(d);
            for (int k = 0; k < d.VariantCount; k++)
            {
                if (variant >= 0 && k != variant) continue;
                string name = d.variantNames != null && k < d.variantNames.Length ? d.variantNames[k] : $"v{k}";
                var src = ReadSource(d.sourcePaths[k], out int sw, out int sh);
                if (src != null)
                {
                    files.Add(WritePng(Path.Combine(outDir, name + "_original.png"), src, sw, sh));
                }

                var px = SVCRender.RenderVariant(d, k, Math.Max(1, scale), out int rw, out int rh);
                if (px != null) files.Add(WritePng(Path.Combine(outDir, name + "_rendered.png"), px, rw, rh));
                if (src != null)
                {
                    var one = Math.Max(1, scale) == 1 ? px : SVCRender.RenderVariant(d, k, 1, out _, out _);
                    if (one != null && one.Length == src.Length) files.Add(WritePng(Path.Combine(outDir, name + "_diff.png"), Diff(src, one), sw, sh));
                    files.Add(WritePng(Path.Combine(outDir, name + "_map.png"), MapImage(d, blocks, src, sw, sh, k), sw, sh));
                }
            }

            return JsonUtility.ToJson(new FileList { files = files.Select(f => f.Replace('\\', '/')).ToArray() }, true);
        }

        [Serializable]
        sealed class FileList
        {
            public string[] files;
        }

        internal static Color32[] ReadSource(string path, out int w, out int h)
        {
            w = h = 0;
            if (SubAssets.IsComposite(path)) return SubAssets.ReadComposite(path, out w, out h);
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (!tex.LoadImage(File.ReadAllBytes(path), false)) return null;
                w = tex.width;
                h = tex.height;
                return tex.GetPixels32();
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        static string WritePng(string path, Color32[] px, int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            try
            {
                tex.SetPixels32(px);
                tex.Apply(false, false);
                File.WriteAllBytes(path, tex.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }

            return path;
        }

        static Color32[] Diff(Color32[] a, Color32[] b)
        {
            var o = new Color32[a.Length];
            for (int i = 0; i < a.Length; i++)
            {
                float aa = a[i].a / 255f, ba = b[i].a / 255f, d = 0, lum = 0;
                for (int c = 0; c < 3; c++)
                {
                    float ca = a[i][c] / 255f * aa + 0.5f * (1 - aa), cb = b[i][c] / 255f * ba + 0.5f * (1 - ba);
                    d = Math.Max(d, Math.Abs(ca - cb));
                    lum += ca / 3f;
                }

                float v = Mathf.Clamp01(d * 4), g = lum * 0.3f;
                o[i] = new Color32((byte)(Mathf.Clamp01(g + v) * 255), (byte)(g * (1 - v) * 255), (byte)(g * (1 - v) * 255), 255);
            }

            return o;
        }

        static Color32[] MapImage(SvcSetData d, BlockInfo[] blocks, Color32[] src, int sw, int sh, int k)
        {
            var o = new Color32[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                // 灰色の背景に合成して少し暗く (枠を見やすく)
                float a = src[i].a / 255f;
                o[i] = new Color32((byte)((src[i].r * a + 128 * (1 - a)) * 0.8f), (byte)((src[i].g * a + 128 * (1 - a)) * 0.8f), (byte)((src[i].b * a + 128 * (1 - a)) * 0.8f), 255);
            }

            var ir = d.report.indexRect;
            var (ox, oy) = AlignOffset(d, k);
            // 縮小率が 1 未満なら、作業座標 (縮小後) は元画像より小さい
            float mx = sw / (float)Math.Max(1, d.report.sourceWidth), my = sh / (float)Math.Max(1, d.report.sourceHeight);
            // 作業座標の矩形 → 画素 (下から) の枠
            void Frame(int x, int y, int w, int h, Color32 c, int inset)
            {
                int x0 = Mathf.RoundToInt((x + ir.x - ox) * mx), y0 = Mathf.RoundToInt((y + ir.y - oy) * my);
                int x1 = Mathf.RoundToInt((x + w + ir.x - ox) * mx) - 1 - inset, y1 = Mathf.RoundToInt((y + h + ir.y - oy) * my) - 1 - inset;
                x0 += inset;
                y0 += inset;
                for (int xx = x0; xx <= x1; xx++)
                {
                    Put(xx, y0, c);
                    Put(xx, y1, c);
                }

                for (int yy = y0; yy <= y1; yy++)
                {
                    Put(x0, yy, c);
                    Put(x1, yy, c);
                }
            }

            void Put(int x, int y, Color32 c)
            {
                if (x >= 0 && y >= 0 && x < sw && y < sh) o[y * sw + x] = c;
            }

            // ブロックの格子 (薄く)
            int B = d.diceBlock;
            if (B > 0)
            {
                var grid = new Color32(255, 255, 255, 255);
                for (int y = 0; y < sh; y++)
                    for (int x = 0; x < sw; x++)
                    {
                        // 1 つ前の画素と別のブロックなら、境目
                        int Cell(float v, int off, int g) => Mathf.FloorToInt((Mathf.Floor(v + 1e-3f) - off - g) / B);
                        if (Cell(x / mx, ir.x - ox, d.report.gridOffsetX) != Cell((x - 1) / mx, ir.x - ox, d.report.gridOffsetX) ||
                            Cell(y / my, ir.y - oy, d.report.gridOffsetY) != Cell((y - 1) / my, ir.y - oy, d.report.gridOffsetY))
                        {
                            var c = o[y * sw + x];
                            o[y * sw + x] = new Color32((byte)((c.r + grid.r) / 2), (byte)((c.g + grid.g) / 2), (byte)((c.b + grid.b) / 2), 255);
                        }
                    }
            }

            foreach (var b in blocks)
            {
                if (b.variants != "all" && !b.variants.Split(',').Contains(k.ToString())) continue;
                if (b.kind == "shrunk") Frame(b.x, b.y, b.w, b.h, new Color32(255, 60, 60, 255), 0);
                if (b.kind == "magnified") Frame(b.x, b.y, b.w, b.h, new Color32(60, 120, 255, 255), 0);
                if (b.kind == "shared")
                {
                    Frame(b.x, b.y, b.w, b.h, new Color32(255, 220, 0, 255), 1);
                    if (b.srcX >= 0)
                    {
                        // 共有先の左下の画素が元のどこか (向きによって元の区間の別の角) から、元の範囲を求める
                        SpriteVariantBuilder.DiceLayout.Xf(b.orientation, b.w, b.h, 0, 0, out int si, out int sj);
                        int ow = (b.orientation & 1) != 0 ? b.h : b.w, oh = (b.orientation & 1) != 0 ? b.w : b.h;
                        Frame(b.srcX - si, b.srcY - sj, ow, oh, new Color32(0, 230, 0, 255), 0);
                    }
                }

                if (b.variants != "all") Frame(b.x, b.y, b.w, b.h, new Color32(255, 255, 255, 255), 2);
            }

            // 目安の画質を下回る区画 (6 × 6)
            var r = d.report;
            if (r.cellDiff != null && r.cellDiff.Length >= (k + 1) * 36)
            {
                int N = 6;
                for (int c = 0; c < N * N; c++)
                {
                    float df = r.cellDiff[k * N * N + c];
                    if (float.IsNaN(df) || df >= 0) continue;
                    int cx = c % N, cy = c / N;
                    int x0 = sw * cx / N, x1 = sw * (cx + 1) / N - 1, y0 = sh * cy / N, y1 = sh * (cy + 1) / N - 1;
                    var col = new Color32(255, 0, 255, 255);
                    for (int x = x0; x <= x1; x++)
                    {
                        Put(x, y0 + 2, col);
                        Put(x, y1 - 2, col);
                    }

                    for (int y = y0; y <= y1; y++)
                    {
                        Put(x0 + 2, y, col);
                        Put(x1 - 2, y, col);
                    }
                }
            }

            return o;
        }

        static int Mod(int a, int m) => ((a % m) + m) % m;

        // ------------------------------------------------------------------ 作る

        /// <summary>
        /// セットを作り直す。overridesJson (設定の一部の JSON。例 {"magnifyLambda":0.012,"snapPaletteCoords":true}) を今の設定に上書きする。
        /// 元画像・色違いの名前は .svcset のもの。戻り値は Describe (ブロックなし)。
        /// </summary>
        public static string Build(string svcsetPath, string overridesJson = null)
        {
            var d = SvcSetFile.ReadHeaderOnly(svcsetPath);
            var s = (d.settings ?? new SpriteVariantBuildSettings()).Clone();
            if (!string.IsNullOrEmpty(overridesJson)) JsonUtility.FromJsonOverwrite(overridesJson, s);
            BuildWith(svcsetPath, d, s);
            return Describe(svcsetPath, false);
        }

        /// <summary>
        /// ブロックごとの指定を足して作り直す。editsJson は SVCBlockEdit の配列を {"items":[...]} で包んだ JSON
        /// (例 {"items":[{"kind":0,"on":true,"x":120,"y":80,"w":1,"h":1}]})。clear = true ならすでにあるブロックの指定を消してから足す。
        /// 座標は作業座標 (ImageToWork で変換)。戻り値は Describe (ブロックなし)。
        /// </summary>
        public static string AddEditsAndBuild(string svcsetPath, string editsJson, bool clear = false)
        {
            var d = SvcSetFile.ReadHeaderOnly(svcsetPath);
            var s = (d.settings ?? new SpriteVariantBuildSettings()).Clone();
            if (clear) s.blockEdits.Clear();
            var items = JsonUtility.FromJson<EditList>(editsJson);
            if (items?.items != null) s.blockEdits.AddRange(items.items);
            BuildWith(svcsetPath, d, s);
            return Describe(svcsetPath, false);
        }

        [Serializable]
        sealed class EditList
        {
            public List<SVCBlockEdit> items;
        }

        // ------------------------------------------------------------------ 正規表現でまとめて作る

        [Serializable]
        public sealed class BatchItem
        {
            public string set;
            public string output;
            public string[] images;
            public string status; // "built" / "skipped" (変更なし) / "planned" (dryRun) / "error"
            public string error;
            public int indexBytes, paletteBytes;
            public float minPsnr;
            public string subAssetPattern; // BuildBySimilarity が決めたサブアセットの正規表現 (空 = 分けない)
        }

        [Serializable]
        sealed class BatchList
        {
            public BatchItem[] items;
        }

        /// <summary>
        /// 正規表現でまとめて作る (SVCBatch)。folder の中の画像 (Assets/… のパス) に pattern を当て、名前付きグループ set (無ければ 1 番目のグループ)
        /// の値が同じ画像を 1 組にして、組ごとに .svcset を作る。output は保存先 ({dir}・{set}・$1・${名前} が使える。既定 "{dir}/{set}")。
        /// overridesJson は既定の設定に上書きする設定の JSON (例 {"shareDeltaE":8,"shareByLines":true})。
        /// dryRun = true なら作らずに組を返す。戻り値は組ごとの結果の JSON ({"items":[...]})。
        /// </summary>
        public static string BuildByRegex(string folder, string pattern, string output = null, string overridesJson = null,
            bool skipIfUpToDate = true, bool dryRun = false, bool recursive = true) =>
            BuildGroups(SVCBatch.Plan(folder, pattern, output, recursive), overridesJson, skipIfUpToDate, dryRun);

        /// <summary>
        /// 画像を見比べて色違いの組を作り、まとめて作る (SVCSimilarImages)。threshold = 似ている度の下限 (0〜1)。組の名前は辞書順で先頭の画像。
        /// acrossFolders = 別のフォルダの画像とも組にする、subAssets = 同じ色違いの別の部品を 1 つの .svcset にまとめる。ほかは BuildByRegex と同じ。
        /// </summary>
        public static string BuildBySimilarity(string folder, float threshold = SVCSimilarImages.DefaultThreshold, string output = null, string overridesJson = null,
            bool skipIfUpToDate = true, bool dryRun = false, bool recursive = true, bool acrossFolders = false, bool subAssets = true) =>
            BuildGroups(SVCSimilarImages.Plan(folder, threshold, output, recursive, acrossFolders, subAssets, out _), overridesJson, skipIfUpToDate, dryRun);

        static string BuildGroups(List<SVCBatch.Group> groups, string overridesJson, bool skipIfUpToDate, bool dryRun)
        {
            var items = groups.Select(g => new BatchItem { set = g.set, output = g.output, images = g.images, subAssetPattern = g.subAssetPattern, status = "planned" }).ToArray();
            if (!dryRun && groups.Count > 0)
            {
                var s = new SpriteVariantBuildSettings();
                if (!string.IsNullOrEmpty(overridesJson)) JsonUtility.FromJsonOverwrite(overridesJson, s);
                var results = SVCBatch.Build(groups, s, skipIfUpToDate);
                for (int i = 0; i < items.Length && i < results.Count; i++)
                {
                    var r = results[i];
                    var it = items[i];
                    it.status = !r.Succeeded ? "error" : r.skipped ? "skipped" : "built";
                    it.error = r.error?.Message;
                    var d = r.data ?? (File.Exists(it.output) ? SvcSetFile.ReadHeaderOnly(it.output) : null);
                    if (d?.report != null)
                    {
                        it.indexBytes = (int)d.report.indexBytes;
                        it.paletteBytes = (int)d.report.paletteBytes;
                        it.minPsnr = d.report.psnr != null && d.report.psnr.Length > 0 ? d.report.psnr.Min() : 0;
                    }
                }
            }

            return JsonUtility.ToJson(new BatchList { items = items }, true);
        }

        /// <summary>今のブロックの指定の一覧 (JSON。{"items":[...]})。</summary>
        public static string GetEdits(string svcsetPath)
        {
            var d = SvcSetFile.ReadHeaderOnly(svcsetPath);
            return JsonUtility.ToJson(new EditList { items = d.settings?.blockEdits ?? new List<SVCBlockEdit>() }, true);
        }

        static void BuildWith(string svcsetPath, SvcSetData d, SpriteVariantBuildSettings s)
        {
            var req = new SpriteVariantBuilder.BuildRequest
            {
                sourcePaths = d.InputPaths,
                outputPath = svcsetPath,
                settings = s,
                variantNames = d.InputNames,
            };
            SpriteVariantBuilder.Build(req, new SpriteVariantBuilder.BuildOptions { skipIfUpToDate = false, showProgress = true, logResult = true });
        }
    }
}
