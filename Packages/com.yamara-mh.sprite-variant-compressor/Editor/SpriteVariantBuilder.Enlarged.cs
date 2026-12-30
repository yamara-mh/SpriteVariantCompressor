using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    public static partial class SpriteVariantBuilder
    {
        static readonly Dictionary<string, float> s_enlargedBaseline = new Dictionary<string, float>();

        /// <summary>
        /// 2 倍に拡大して表示したときの画質を測り、レポートに入れる。正しい絵は、元画像 (手直しがあれば当てたもの) を waifu2x で 2 倍にしたもの。
        /// 目安は、元画像をそのまま (縮小したセットなら同じ縮小率で縮小して) 圧縮し、描くときと同じ補間で 2 倍にしたもの。
        /// できあがったデータに 1 回だけ使う (自動調整の試行では測らない)。戻り値 = ログ。
        /// </summary>
        static string MeasureEnlarged(SvcSetData data, IList<Texture2D> sources, SpriteVariantBuildSettings settings)
        {
            var r = data?.report;
            if (r == null || !r.measured || settings.upscaleHint <= 0 || settings.filterMode == SVCFilter.Point) return "";
            int K = sources.Count;
            if (K == 0 || (long)sources[0].width * sources[0].height * K > UpscaleChoicePixels) return "";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Progress(SVCLoc.T("拡大表示の画質を計測中", "Measuring quality at 2x"), 0.965f);
            float ds = r.downscale <= 0f || r.downscale >= 0.999f ? 1f : r.downscale;
            var dsMethod = (settings.HasBase ? BaseSettings(settings.baseSetGuid) : settings)?.downscaleMethod ?? SVCDownscale.Fit;
            var baseFmt = SVCFormats.ToTextureFormat(settings.baselineBlock);
            float[] ours = new float[K], refs = new float[K];
            for (int k = 0; k < K; k++)
            {
                var px = Retouch.Apply(TextureUtil.ReadSourcePixels(sources[k], out int W, out int H), W, H, settings.retouch, k);
                px = AntiAlias.Source(px, W, H, sources[k], settings, k);
                var up = Upscaler.Get(Downscaler.Premul(px), W, H, gpu: settings.useGpu);
                if (up == null) return "";
                up.Need(new[] { new RectInt(0, 0, W, H) });
                var img = SVCRender.RenderVariant(data, k, 2, out int w, out int h);
                if (img == null || w != W * 2 || h != H * 2) return "";
                var truth = Straight(up.pixels);
                var grid = new Quality.Grid(0, 0, w, h);
                Flip.ClearCache(); // 2 倍の絵は大きいので、覚えておくのは今の絵の下ごしらえだけにする
                ours[k] = Quality.MeanStraight(truth, img, grid);
                if (!r.baselineMeasured) continue;
                string key = BaselineKey(px, W, H, baseFmt, settings.compressionQuality, ds, dsMethod) + $"|2x {Downscaler.easu}";
                if (!s_enlargedBaseline.TryGetValue(key, out refs[k]))
                {
                    int nw = W, nh = H;
                    var small = ds < 1f ? Downscaler.Apply(new[] { px }, W, H, ds, dsMethod, out nw, out nh)[0] : px;
                    var dec = TextureUtil.CompressAndDecode(small, nw, nh, baseFmt, settings.compressionQuality, out _, out _);
                    s_enlargedBaseline[key] = refs[k] = dec == null ? float.NaN : Quality.MeanStraight(truth, Downscaler.Stretch(dec, nw, nh, w, h), grid);
                }
            }

            r.psnrEnlarged = ours;
            if (r.baselineMeasured) r.baselinePsnrEnlarged = refs;
            return $"  quality at 2x vs waifu2x: {string.Join(", ", ours.Select(v => v.ToString("F2")))} dB" +
                   (r.baselineMeasured ? $" (reference {string.Join(", ", refs.Select(v => v.ToString("F2")))})" : "") + $": {sw.Elapsed.TotalSeconds:F2}s\n";
        }

        /// <summary>
        /// 比較で正しいものとして使う絵を PNG で保存する (設定の「waifu2x の参考度合い」の右クリックから): 手直しを当てた元画像 (番号_名前.png) と、
        /// その waifu2x の 2 倍 (番号_名前_waifu2x.png)。戻り値 = 保存したフォルダ (プロジェクトの Temp の中。Unity を閉じると消える)。
        /// </summary>
        internal static string SaveReferences(IList<Texture2D> sources, SpriteVariantBuildSettings settings)
        {
            string set = string.Join("_", AssetDatabase.GetAssetPath(sources[0]).Split(Path.GetInvalidFileNameChars()));
            string dir = "Temp/SpriteVariantCompressorReference/" + Path.GetFileNameWithoutExtension(set);
            Directory.CreateDirectory(dir);
            for (int k = 0; k < sources.Count; k++)
            {
                var px = Retouch.Apply(TextureUtil.ReadSourcePixels(sources[k], out int W, out int H), W, H, settings.retouch, k);
                px = AntiAlias.Source(px, W, H, sources[k], settings, k);
                string name = string.Join("_", $"{k + 1}_{sources[k].name}".Split(Path.GetInvalidFileNameChars()));
                File.WriteAllBytes($"{dir}/{name}.png", TextureUtil.EncodePng(px, W, H));
                var up = Upscaler.Get(Downscaler.Premul(px), W, H, gpu: settings.useGpu);
                if (up == null) continue;
                up.Need(new[] { new RectInt(0, 0, W, H) });
                File.WriteAllBytes($"{dir}/{name}_waifu2x.png", TextureUtil.EncodePng(Straight(up.pixels), W * 2, H * 2));
            }

            return dir;
        }

        /// <summary>手直し画像を作れるか (waifu2x か、AI の手直しを使うセット。元画像に手直しが入っているセットも)。</summary>
        public static bool CanImportRetouched(SvcSetData data) => data?.settings != null && data.IsBuilt &&
            (data.settings.upscaleHint > 0 || data.settings.aiRetouch || data.settings.retouch != null && data.settings.retouch.Any(r => r.Paints));

        /// <summary>手直し画像を入れるフォルダ (.svcset のとなり)。</summary>
        public static string RetouchedFolder(string svcsetPath) =>
            $"{Path.GetDirectoryName(svcsetPath)?.Replace('\\', '/')}/{Path.GetFileNameWithoutExtension(svcsetPath)}_Retouched";

        /// <summary>
        /// ビルドで手本にした絵 (手直しを当てた元画像。waifu2x を使うセットでは、その 2 倍) を、Sprite としてプロジェクトに入れる。元画像のファイルは変えない。
        /// Pixels Per Unit とピボットは、シーンで元画像と同じ大きさ・位置になるようにする。前に入れた同じ名前の画像は上書きする。戻り値 = 画像のパス。
        /// </summary>
        public static string[] ImportRetouched(string svcsetPath)
        {
            var data = SvcSetFile.Read(svcsetPath);
            if (!CanImportRetouched(data))
                throw new InvalidOperationException(SVCLoc.T("「waifu2x の参考度合い」が 0 で、AI の手直しも使っていないセットです。", "This set uses neither waifu2x nor AI retouching."));
            var s = data.settings;
            var images = new List<(string path, Color32[] px, int w, int h)>();
            for (int k = 0; k < data.sourcePaths.Length; k++)
            {
                if (!data.HasParts)
                {
                    string path = data.sourcePaths[k];
                    var px = TextureUtil.ReadSourcePixels(Load(path), out int w, out int h);
                    images.Add((path, Retouch.Apply(px, w, h, s.retouch, k), w, h));
                    continue;
                }

                // サブアセット: 手直しの座標は、まとめた画像のもの。当ててから 1 枚ずつに切り出す
                var all = Retouch.Apply(SubAssets.ReadComposite(data.sourcePaths[k], out int cw, out int ch), cw, ch, s.retouch, k);
                foreach (var p in data.parts)
                {
                    string path = SubAssets.PartSource(data.sourcePaths[k], p);
                    if (path == null || images.Any(i => i.path == path)) continue; // 画像の無い組み合わせは、ほかの組の絵を使っている
                    Load(path);
                    var part = new Color32[p.w * p.h];
                    for (int y = 0; y < p.h; y++) Array.Copy(all, (p.y + y) * cw + p.x, part, y * p.w, p.w);
                    images.Add((path, part, p.w, p.h));
                }
            }

            string dir = RetouchedFolder(svcsetPath);
            Directory.CreateDirectory(dir);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var made = new List<string>();
            for (int i = 0; i < images.Count; i++)
            {
                var (path, px, w, h) = images[i];
                Progress(Path.GetFileName(path), (float)i / images.Count);
                var source = Load(path);
                // サブアセットでは、「ならさない」の範囲 (まとめた画像の座標) は使わない
                px = data.HasParts ? AntiAlias.Apply(px, w, h, AntiAlias.Strength(s) / 100f) : AntiAlias.Source(px, w, h, source, s, i);
                int scale = 1;
                var up = s.upscaleHint > 0 ? Upscaler.Get(Downscaler.Premul(px), w, h, gpu: s.useGpu) : null;
                if (up != null)
                {
                    up.Need(new[] { new RectInt(0, 0, w, h) });
                    (px, scale) = (Straight(up.pixels), 2);
                }

                string name = Path.GetFileNameWithoutExtension(path);
                if (!names.Add(name)) names.Add(name = $"{name}_{i + 1}"); // 別のフォルダの同じ名前の画像
                string output = $"{dir}/{name}.png";
                File.WriteAllBytes(output, TextureUtil.EncodePng(px, w * scale, h * scale));
                AssetDatabase.ImportAsset(output, ImportAssetOptions.ForceSynchronousImport);
                GetSpriteInfo(source, w, h, out var pivot, out float ppu);
                var ti = (TextureImporter)AssetImporter.GetAtPath(output);
                ti.textureType = TextureImporterType.Sprite;
                ti.spriteImportMode = SpriteImportMode.Single;
                ti.spritePixelsPerUnit = ppu * scale;
                ti.alphaIsTransparency = true;
                ti.mipmapEnabled = false;
                ti.maxTextureSize = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.Max(w, h) * scale), 2048, 16384);
                ti.textureCompression = TextureImporterCompression.Uncompressed;
                var ts = new TextureImporterSettings();
                ti.ReadTextureSettings(ts);
                ts.spriteAlignment = (int)SpriteAlignment.Custom;
                ts.spritePivot = new Vector2(pivot.x / w, pivot.y / h);
                ti.SetTextureSettings(ts);
                ti.SaveAndReimport();
                made.Add(output);
            }

            return made.ToArray();

            static Texture2D Load(string path) => AssetDatabase.LoadAssetAtPath<Texture2D>(path) ??
                throw new InvalidOperationException(SVCLoc.T("元画像が見つかりません: ", "Source image not found: ") + path);
            static void Progress(string name, float t) =>
                EditorUtility.DisplayProgressBar("Sprite Variant Compressor", SVCLoc.T("手直し画像を作っています: ", "Making the retouched images: ") + name, t);
        }

        /// <summary>乗算済みの色 → ストレートアルファ。</summary>
        static Color32[] Straight(Color32[] pm)
        {
            var res = new Color32[pm.Length];
            System.Threading.Tasks.Parallel.For(0, pm.Length, i =>
            {
                var c = pm[i];
                if (c.a == 0) return;
                byte U(byte v) => (byte)Math.Min(255, (v * 255 + c.a / 2) / c.a);
                res[i] = new Color32(U(c.r), U(c.g), U(c.b), c.a);
            });
            return res;
        }
    }
}
