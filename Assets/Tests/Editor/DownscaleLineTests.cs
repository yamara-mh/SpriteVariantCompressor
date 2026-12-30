using System;
using System.Reflection;
using NUnit.Framework;
using SpriteVariantCompressor.Editor;
using UnityEngine;

namespace SpriteVariantCompressor.Tests
{
    /// <summary>縮小で (リニア・ガンマ色空間とも)、明るい地の細い暗い線が、元画像を画面に出したときより濃く太くならないことを確かめる。</summary>
    public sealed class DownscaleLineTests
    {
        static readonly Type Downscaler = typeof(SpriteVariantBuilder).Assembly.GetType("SpriteVariantCompressor.Editor.Downscaler");
        const BindingFlags Any = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        const int S = 96;

        /// <summary>白い地に、少し傾いた幅 1.5 画素ほどの暗い線 (地が真っ白なので、線のまわりを明るくして暗さを打ち消せない)。</summary>
        static Color32[] Line()
        {
            var px = new Color32[S * S];
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    float d = Mathf.Abs(x - (S * 0.5f + (y - S * 0.5f) * 0.3f));
                    byte v = (byte)Mathf.Lerp(40, 255, Mathf.Clamp01(d - 0.25f));
                    px[y * S + x] = new Color32(v, v, v, 255);
                }

            return px;
        }

        /// <summary>元画像を標準の Sprite で 2 倍の大きさに描いた絵 (linear ならリニアの光の量、でなければ画素の値のままバイリニア) の、画素の値 (sRGB)。</summary>
        static float[] Shown(Color32[] px, bool linear)
        {
            float At(int x, int y)
            {
                float v = px[Mathf.Clamp(y, 0, S - 1) * S + Mathf.Clamp(x, 0, S - 1)].g / 255f;
                return linear ? Mathf.GammaToLinearSpace(v) : v;
            }

            var res = new float[S * S * 4];
            for (int y = 0; y < S * 2; y++)
                for (int x = 0; x < S * 2; x++)
                {
                    float sx = (x + 0.5f) / 2 - 0.5f, sy = (y + 0.5f) / 2 - 0.5f;
                    int x0 = Mathf.FloorToInt(sx), y0 = Mathf.FloorToInt(sy);
                    float v = Mathf.Lerp(Mathf.Lerp(At(x0, y0), At(x0 + 1, y0), sx - x0), Mathf.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), sx - x0), sy - y0);
                    res[y * S * 2 + x] = linear ? Mathf.LinearToGammaSpace(v) : v;
                }

            return res;
        }

        /// <summary>縮小率 0.75 で縮小して FSR 1 で 2 倍の大きさに描いた絵と want の差: 暗すぎる量の平均と、RMS (0〜255)。</summary>
        static (double darker, double rms) Diff(float[] want, Color32[] px, bool linear, bool shown)
        {
            FieldInfo easu = Downscaler.GetField("easu", Any), shape = Downscaler.GetField("shape", Any), blend = Downscaler.GetField("linearBlend", Any), enabled = Downscaler.GetField("ShownEnabled", Any);
            var old = (easu.GetValue(null), shape.GetValue(null), blend.GetValue(null), enabled.GetValue(null));
            try
            {
                easu.SetValue(null, true);
                shape.SetValue(null, false);
                blend.SetValue(null, linear);
                enabled.SetValue(null, shown);
                var apply = Downscaler.GetMethod("Apply", Any, null, new[] { typeof(Color32[][]), typeof(int), typeof(int), typeof(float), typeof(SVCDownscale), typeof(int).MakeByRefType(), typeof(int).MakeByRefType() }, null);
                var args = new object[] { new[] { px }, S, S, 0.75f, SVCDownscale.Fit, 0, 0 };
                var small = ((Color32[][])apply.Invoke(null, args))[0];
                var up = (Color32[])Downscaler.GetMethod("Stretch", Any).Invoke(null, new object[] { small, args[5], args[6], S * 2, S * 2 });
                double sum = 0, sq = 0;
                for (int i = 0; i < up.Length; i++)
                {
                    double d = want[i] * 255 - up[i].g;
                    sum += d;
                    sq += d * d;
                }

                return (sum / up.Length, Math.Sqrt(sq / up.Length));
            }
            finally
            {
                easu.SetValue(null, old.Item1);
                shape.SetValue(null, old.Item2);
                blend.SetValue(null, old.Item3);
                enabled.SetValue(null, old.Item4);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ThinDarkLinesAreNotDarkerThanShownOriginal(bool linear)
        {
            var px = Line();
            var want = Shown(px, linear);
            var before = Diff(want, px, linear, false);
            var after = Diff(want, px, linear, true);
            string log = $"darker {before.darker:F3} -> {after.darker:F3}, rms {before.rms:F2} -> {after.rms:F2}";
            TestContext.WriteLine(log);
            Assert.Greater(before.darker, 0, log);
            Assert.Less(Math.Abs(after.darker), before.darker * 0.6, log);
            Assert.Less(after.rms, before.rms, log);
        }
    }
}
