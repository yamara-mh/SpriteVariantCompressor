using System.Linq;
using NUnit.Framework;
using SpriteVariantCompressor.Editor;
using UnityEditor;

namespace SpriteVariantCompressor.Tests
{
    /// <summary>朝・昼・夜の風景 3 枚をカラーシフトでビルドし、「中間の見た目」で容量が減り、画質がほとんど下がらないことを確かめる。</summary>
    public sealed class LandscapeShiftTests
    {
        const string Folder = "Assets/__SpriteVariantCompressorShiftTest";
        static readonly string[] Sources = { "1_morning", "2_noon", "3_night" };

        SpriteVariantReport _off, _on;

        static SpriteVariantReport Build(int middle) => SpriteVariantBuilder.Build(new SpriteVariantBuilder.BuildRequest
        {
            sourcePaths = Sources.Select(s => $"Assets/TestImages/Landscape/landscape_{s}.png").ToArray(),
            outputPath = $"{Folder}/landscape_{middle}.svcset",
            settings = new SpriteVariantBuildSettings { colorMethod = SVCColorMethod.Shift, sharedMiddle = middle },
        }, new SpriteVariantBuilder.BuildOptions { showProgress = false, logResult = false }).data.report;

        [OneTimeSetUp]
        public void BuildBoth()
        {
            AssetDatabase.DeleteAsset(Folder);
            AssetDatabase.CreateFolder("Assets", Folder.Substring("Assets/".Length));
            _off = Build(0);
            _on = Build(new SpriteVariantBuildSettings().sharedMiddle);
        }

        [OneTimeTearDown]
        public void CleanUp() => AssetDatabase.DeleteAsset(Folder);

        [Test]
        public void MiddleLookMakesItSmaller()
        {
            // 0.125.0 で 260 → 249 KB
            Assert.Less(_on.TotalBytes, _off.TotalBytes * 0.98f);
            Assert.Less(_on.distTextureBytes, _off.distTextureBytes);
        }

        [Test]
        public void MiddleLookKeepsQuality()
        {
            // 0.125.0 で平均 −0.13 dB、一番下がる昼 (基準の絵) で −0.29 dB
            Assert.Greater(_on.psnr.Average(), _off.psnr.Average() - 0.3f);
            for (int k = 0; k < Sources.Length; k++) Assert.Greater(_on.psnr[k], _off.psnr[k] - 0.6f, Sources[k]);
        }
    }
}
