using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
                var up = Upscaler.Get(Downscaler.Premul(px), W, H);
                if (up == null) return "";
                up.Need(new[] { new RectInt(0, 0, W, H) });
                var img = SVCRender.RenderVariant(data, k, 2, out int w, out int h);
                if (img == null || w != W * 2 || h != H * 2) return "";
                var truth = Straight(up.pixels);
                var grid = new Quality.Grid(0, 0, w, h);
                ours[k] = Quality.PsnrStraight(truth, img, grid, out _);
                if (!r.baselineMeasured) continue;
                string key = BaselineKey(px, W, H, baseFmt, settings.compressionQuality, ds, dsMethod) + $"|2x {Downscaler.easu}";
                if (!s_enlargedBaseline.TryGetValue(key, out refs[k]))
                {
                    int nw = W, nh = H;
                    var small = ds < 1f ? Downscaler.Apply(new[] { px }, W, H, ds, dsMethod, out nw, out nh)[0] : px;
                    var dec = TextureUtil.CompressAndDecode(small, nw, nh, baseFmt, settings.compressionQuality, out _, out _);
                    s_enlargedBaseline[key] = refs[k] = dec == null ? float.NaN : Quality.PsnrStraight(truth, Downscaler.Stretch(dec, nw, nh, w, h), grid, out _);
                }
            }

            r.psnrEnlarged = ours;
            if (r.baselineMeasured) r.baselinePsnrEnlarged = refs;
            return $"  quality at 2x vs waifu2x: {string.Join(", ", ours.Select(v => v.ToString("F2")))} dB" +
                   (r.baselineMeasured ? $" (reference {string.Join(", ", refs.Select(v => v.ToString("F2")))})" : "") + $": {sw.Elapsed.TotalSeconds:F2}s\n";
        }

        /// <summary>比較で正しいものとして使う絵の保存先 (プロジェクトのフォルダから。Unity を閉じると消える)。</summary>
        internal static string ReferenceFolder(string svcsetPath) => "Temp/SpriteVariantCompressorReference/" + Path.ChangeExtension(svcsetPath, null).Replace('\\', '/').Replace('/', '_');

        /// <summary>手直しを当てた元画像 (番号_名前.png) と、その waifu2x の 2 倍 (番号_名前_waifu2x.png) を保存する。書けなくてもビルドは続ける。戻り値 = ログ。</summary>
        static string SaveReferences(string svcsetPath, IList<Texture2D> sources, SpriteVariantBuildSettings settings, IList<string> variantNames)
        {
            string dir = ReferenceFolder(svcsetPath);
            try
            {
                Directory.CreateDirectory(dir);
                for (int k = 0; k < sources.Count; k++)
                {
                    var px = Retouch.Apply(TextureUtil.ReadSourcePixels(sources[k], out int W, out int H), W, H, settings.retouch, k);
                    string name = string.Join("_", $"{k + 1}_{variantNames[k]}".Split(Path.GetInvalidFileNameChars()));
                    File.WriteAllBytes($"{dir}/{name}.png", TextureUtil.EncodePng(px, W, H));
                    var up = Upscaler.Get(Downscaler.Premul(px), W, H);
                    if (up == null) continue;
                    up.Need(new[] { new RectInt(0, 0, W, H) });
                    File.WriteAllBytes($"{dir}/{name}_waifu2x.png", TextureUtil.EncodePng(Straight(up.pixels), W * 2, H * 2));
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[SpriteVariantCompressor] {SVCLoc.T("比較用の画像を保存できませんでした", "Could not save the reference images")}: {e.Message}");
                return "";
            }

            return $"  reference images: {Path.GetFullPath(dir)}\n";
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
