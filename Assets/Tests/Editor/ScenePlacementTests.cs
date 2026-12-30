using System.Linq;
using NUnit.Framework;
using SpriteVariantCompressor.Editor;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Tests
{
    /// <summary>「シーンにプレビューを並べる」と「シーンにオリジナルを並べる」が、別の親の下の、重なる位置に置くことを確かめる。</summary>
    public sealed class ScenePlacementTests
    {
        const string Folder = "Assets/__SpriteVariantCompressorPlacementTest";
        /// <summary>1 枚の画像の大きさと、絵のある範囲 (まわりは透明。左右・上下で余白が違う)。</summary>
        const int W = 160, H = 128;
        static readonly RectInt[] Shapes = { new RectInt(40, 10, 100, 80), new RectInt(8, 30, 90, 90) };

        [OneTimeSetUp]
        public void MakeSources()
        {
            AssetDatabase.DeleteAsset(Folder);
            AssetDatabase.CreateFolder("Assets", Folder.Substring("Assets/".Length));
            foreach (string color in new[] { "red", "blue" })
                for (int s = 0; s < 2; s++)
                {
                    var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
                    var px = new Color32[W * H];
                    var r = Shapes[s];
                    for (int y = r.yMin; y < r.yMax; y++)
                        for (int x = r.xMin; x < r.xMax; x++)
                            px[y * W + x] = (x / 16 + y / 16) % 2 == 0 ? new Color32(250, 240, 220, 255) : color == "red" ? new Color32(200, 40, 40, 255) : new Color32(40, 60, 200, 255);
                    tex.SetPixels32(px);
                    string path = $"{Folder}/{color}_{s}.png";
                    System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
                    Object.DestroyImmediate(tex);
                    AssetDatabase.ImportAsset(path);
                    var ti = (TextureImporter)AssetImporter.GetAtPath(path);
                    ti.textureType = TextureImporterType.Sprite;
                    ti.spriteImportMode = SpriteImportMode.Single;
                    ti.spritePixelsPerUnit = 80;
                    ti.SaveAndReimport();
                }
        }

        [OneTimeTearDown]
        public void CleanUp() => AssetDatabase.DeleteAsset(Folder);

        [TestCase(false, 1f, false)]
        [TestCase(false, 0.75f, true)]
        [TestCase(true, 0.75f, true)]
        public void OriginalsOverlapPreview(bool parts, float downscale, bool crop)
        {
            var paths = parts ? new[] { "red_0", "red_1", "blue_0", "blue_1" } : new[] { "red_0", "blue_0" };
            var res = SpriteVariantBuilder.Build(new SpriteVariantBuilder.BuildRequest
            {
                sourcePaths = paths.Select(p => $"{Folder}/{p}.png").ToArray(),
                outputPath = $"{Folder}/set_{parts}_{downscale}_{crop}.svcset",
                settings = new SpriteVariantBuildSettings { downscale = downscale, cropToContent = crop, subAssetPattern = parts ? @"^(?<group>.+)_(?<sub>\d+)$" : "" },
            }, new SpriteVariantBuilder.BuildOptions { showProgress = false, logResult = false });
            GameObject preview = null, original = null;
            try
            {
                SVCInspectorGUI.CreatePreview(res.set);
                preview = Selection.activeGameObject;
                SVCInspectorGUI.CreateOriginals(res.set);
                original = Selection.activeGameObject;
                Assert.AreNotSame(preview, original);
                Assert.IsNull(original.transform.parent);
                Assert.AreEqual(preview.transform.position, original.transform.position);
                int n = parts ? 4 : 2;
                Assert.AreEqual(n, preview.transform.childCount);
                Assert.AreEqual(n, original.transform.childCount);
                for (int i = 0; i < n; i++)
                {
                    Transform a = preview.transform.GetChild(i), b = original.transform.GetChild(i);
                    Assert.AreEqual(a.name, b.name);
                    // 絵のある範囲を、メッシュではなく画素で比べる
                    Rect pa = Drawn(a.gameObject), pb = Drawn(b.gameObject);
                    string log = $"{a.name}: {pa} / {pb}";
                    TestContext.WriteLine(log);
                    foreach (float d in new[] { pa.xMin - pb.xMin, pa.xMax - pb.xMax, pa.yMin - pb.yMin, pa.yMax - pb.yMax })
                        Assert.Less(Mathf.Abs(d), 1.5f, log);
                }
            }
            finally
            {
                if (preview != null) Object.DestroyImmediate(preview);
                if (original != null) Object.DestroyImmediate(original);
            }
        }

        /// <summary>「手直し画像をインポート」: 手直しが入り、waifu2x なら 2 倍で、シーンでの大きさは元画像と同じ。</summary>
        [TestCase(false, 50)]
        [TestCase(false, 0)]
        [TestCase(true, 50)]
        public void RetouchedImagesMatchOriginalSize(bool parts, int hint)
        {
            var paths = parts ? new[] { "red_0", "red_1", "blue_0", "blue_1" } : new[] { "red_0", "blue_0" };
            string output = $"{Folder}/retouch_{parts}_{hint}.svcset";
            var settings = new SpriteVariantBuildSettings { upscaleHint = hint, subAssetPattern = parts ? @"^(?<group>.+)_(?<sub>\d+)$" : "" };
            // 手直しの座標は左上が原点。絵の中に緑の四角を塗る
            if (!parts) settings.retouch.Add(new SVCRetouch { tool = "paint", x = 60, y = 50, w = 24, h = 24, color = "#00ff00", strength = 1, variant = -1 });
            var res = SpriteVariantBuilder.Build(new SpriteVariantBuilder.BuildRequest
            {
                sourcePaths = paths.Select(p => $"{Folder}/{p}.png").ToArray(), outputPath = output, settings = settings,
            }, new SpriteVariantBuilder.BuildOptions { showProgress = false, logResult = false });
            Assert.IsTrue(SpriteVariantBuilder.CanImportRetouched(res.data));
            var made = SpriteVariantBuilder.ImportRetouched(output);
            EditorUtility.ClearProgressBar();
            CollectionAssert.AreEquivalent(paths, made.Select(System.IO.Path.GetFileNameWithoutExtension));
            int scale = hint > 0 ? 2 : 1;
            foreach (string path in made)
            {
                var a = AssetDatabase.LoadAssetAtPath<Sprite>($"{Folder}/{System.IO.Path.GetFileName(path)}");
                var b = AssetDatabase.LoadAssetAtPath<Sprite>(path);
                Assert.AreEqual(W * scale, b.texture.width, path);
                Assert.AreEqual(H * scale, b.texture.height, path);
                Assert.Less((a.bounds.size - b.bounds.size).magnitude, 1e-3f, path);
                Assert.Less((a.bounds.center - b.bounds.center).magnitude, 1e-3f, path);
                var tex = new Texture2D(2, 2);
                tex.LoadImage(System.IO.File.ReadAllBytes(path));
                var c = tex.GetPixel(72 * scale, (H - 62) * scale);
                Object.DestroyImmediate(tex);
                Assert.AreEqual(!parts, c.g > 0.9f && c.r < 0.1f && c.b < 0.1f, $"{path}: {c}");
            }
        }

        /// <summary>1 つだけを描いて、色の付いた範囲を返す (元画像の画素の単位。原点は親の位置)。</summary>
        static Rect Drawn(GameObject go)
        {
            const int Layer = 31, Size = 1024;
            const float PerUnit = 80;
            int old = go.layer;
            go.layer = Layer;
            var cg = new GameObject("svc_placement_test_camera") { hideFlags = HideFlags.HideAndDontSave };
            var rt = new RenderTexture(Size, Size, 24);
            var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            try
            {
                var cam = cg.AddComponent<Camera>();
                cam.enabled = false;
                cam.orthographic = true;
                cam.orthographicSize = Size / PerUnit / 2;
                cam.cullingMask = 1 << Layer;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.green;
                cam.allowMSAA = false;
                cam.targetTexture = rt;
                cg.transform.position = go.transform.parent.position + new Vector3(0, 0, -10);
                cam.Render();
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                var px = tex.GetPixels32();
                int x0 = Size, y0 = Size, x1 = -1, y1 = -1;
                for (int i = 0; i < px.Length; i++)
                {
                    // 地は緑。絵 (照明が当たらず黒くても) は緑だけの色にならない
                    if (px[i].g > 128 && px[i].r < 100 && px[i].b < 100) continue;
                    (x0, x1, y0, y1) = (Mathf.Min(x0, i % Size), Mathf.Max(x1, i % Size), Mathf.Min(y0, i / Size), Mathf.Max(y1, i / Size));
                }

                Assert.GreaterOrEqual(x1, 0, go.name + ": 何も描かれていない");
                return Rect.MinMaxRect(x0 - Size / 2, y0 - Size / 2, x1 + 1 - Size / 2, y1 + 1 - Size / 2);
            }
            finally
            {
                RenderTexture.active = null;
                go.layer = old;
                Object.DestroyImmediate(cg);
                Object.DestroyImmediate(rt);
                Object.DestroyImmediate(tex);
            }
        }
    }
}
