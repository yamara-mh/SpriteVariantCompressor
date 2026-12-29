using System.Linq;
using NUnit.Framework;
using SpriteVariantCompressor.Editor;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Tests
{
    /// <summary>サンプルのジャケット 5 色を既定の設定でビルドし、容量・画質・実行時の後始末を確かめる。</summary>
    public sealed class JacketBuildTests
    {
        const string Folder = "Assets/__SpriteVariantCompressorTest";
        static readonly string[] Sources = { "amber", "crimson", "forest", "teal", "violet" };

        SpriteVariantBuilder.Result _result;

        [OneTimeSetUp]
        public void Build()
        {
            AssetDatabase.DeleteAsset(Folder);
            AssetDatabase.CreateFolder("Assets", Folder.Substring("Assets/".Length));
            _result = SpriteVariantBuilder.Build(new SpriteVariantBuilder.BuildRequest
            {
                sourcePaths = Sources.Select(s => $"Assets/Art/jacket_{s}.png").ToArray(),
                outputPath = Folder + "/jacket.svcset",
                settings = new SpriteVariantBuildSettings(),
            }, new SpriteVariantBuilder.BuildOptions { showProgress = false, logResult = false });
        }

        [OneTimeTearDown]
        public void CleanUp()
        {
            _result = null;
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void SetHasAllVariants()
        {
            Assert.IsNotNull(_result.set);
            Assert.AreEqual(Sources.Length, _result.set.VariantCount);
            Assert.IsNotNull(_result.set.sprite);
            Assert.IsNotNull(_result.set.palette);
            Assert.IsNotNull(_result.set.spriteMaterial);
        }

        [Test]
        public void SizeIsWithinLimit()
        {
            // 0.124.0 で目安 (ASTC 8x8) の 21 %
            Assert.Less(_result.data.report.SizeRatio, 0.23f);
        }

        [Test]
        public void QualityIsWithinLimit()
        {
            var r = _result.data.report;
            Assert.AreEqual(Sources.Length, r.psnr.Length);
            Assert.AreEqual(Sources.Length, r.baselinePsnr.Length);
            // 0.124.0 で FLIP の平均 25.1 dB、一番悪い色違いでも目安より +0.9 dB
            Assert.Greater(r.psnr.Average(), 24f);
            for (int i = 0; i < Sources.Length; i++)
                Assert.Greater(r.psnr[i], r.baselinePsnr[i] - 0.3f, Sources[i]);
        }

        [Test]
        public void RuntimeMaterialsAreReleased()
        {
            if (SpriteVariantSet.UserValueSupported) Assert.Ignore("この版の Unity では、色違いごとのマテリアルを実行時に作らない");

            var set = Object.Instantiate(_result.set);
            string prefix = "svc_leak_test";
            set.spriteMaterial = new Material(set.spriteMaterial) { name = prefix };
            var source = set.spriteMaterial;
            var go = new GameObject("svc_leak_test", typeof(SpriteRenderer)) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var renderer = go.GetComponent<SpriteRenderer>();
                for (int i = 0; i < set.VariantCount; i++) set.ApplyTo(renderer, i);
                Assert.AreEqual(set.VariantCount, Count(prefix + "_"));

                // 表示に使っているマテリアルは、セットを捨てても残る
                Object.DestroyImmediate(set);
                EditorUtility.UnloadUnusedAssetsImmediate(true);
                Assert.IsTrue(renderer.sharedMaterial != null);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(source);
            }

            EditorUtility.UnloadUnusedAssetsImmediate(true);
            Assert.AreEqual(0, Count(prefix + "_"));
        }

        static int Count(string prefix) => Resources.FindObjectsOfTypeAll<Material>().Count(m => m.name.StartsWith(prefix));
    }
}
