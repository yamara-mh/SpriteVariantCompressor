// 解説サイト (Site/) で使う実物のデータを書き出す。Unity MCP の execute_code に渡す本文 (クラスではなくメソッドの中身)。
// 先頭の outDir を書き出し先の絶対パスに変えて使う。プロジェクトのファイルは変えない (ビルドはメモリの上だけ)。
//   atlas.png     実際のインデックス画像 (RGB = パレットの横)
//   diff.png      1 色目の、元画像との差
//   uv.png        元画像の並びに戻したインデックス (R = パレットの横、G = パレットの縦)。1 色目の区画で作る
//   palettes.bin  パレット (乗算済み RGBA、下の行から、色違いの順)
//   data.json     容量・区画の一覧
string outDir = "OUTDIR";
string folder = "Assets/Art";
var any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
var asm = typeof(SpriteVariantCompressor.Editor.SpriteVariantBuilder).Assembly;
var render = asm.GetType("SpriteVariantCompressor.Editor.SVCRender").GetMethod("RenderVariant", any);
var decode = asm.GetType("SpriteVariantCompressor.Editor.TextureUtil").GetMethod("DecodePng", any);
var agent = typeof(SpriteVariantCompressor.Editor.SpriteVariantAgent);
System.IO.Directory.CreateDirectory(outDir);
var paths = System.Linq.Enumerable.ToList(System.Linq.Enumerable.OrderBy(System.Linq.Enumerable.Where(System.Linq.Enumerable.Select(
    AssetDatabase.FindAssets("t:Texture2D", new[] { folder }), g => AssetDatabase.GUIDToAssetPath(g)), p => p.EndsWith(".png")), p => p, System.StringComparer.Ordinal));
var tex = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(paths, p => AssetDatabase.LoadAssetAtPath<Texture2D>(p)));
var names = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(paths, p => System.IO.Path.GetFileNameWithoutExtension(p)));
var settings = new SpriteVariantCompressor.Editor.SpriteVariantBuildSettings();
string log;
var d = SpriteVariantCompressor.Editor.SpriteVariantBuilder.BuildData(tex, paths, settings, names, out log);

System.Action<string, Color32[], int, int> write = (name, px, w, h) =>
{
    var t = new Texture2D(w, h, TextureFormat.RGBA32, false);
    t.SetPixels32(px);
    System.IO.File.WriteAllBytes(System.IO.Path.Combine(outDir, name), t.EncodeToPNG());
    UnityEngine.Object.DestroyImmediate(t);
};

// 仕上がりの絵 (確認用に 1 色目だけ)
var ra = new object[] { d, 0, 1, 0, 0, false };
var rendered = (Color32[])render.Invoke(null, ra);
write("rendered_0.png", rendered, (int)ra[3], (int)ra[4]);

// 元画像との差 (「結果」タブの区画のマップと同じ計算)
var rawTex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
rawTex.LoadImage(System.IO.File.ReadAllBytes(paths[0]));
var drawnTex = new Texture2D((int)ra[3], (int)ra[4], TextureFormat.RGBA32, false);
drawnTex.SetPixels32(rendered);
drawnTex.Apply();
var diffTex = (Texture2D)asm.GetType("SpriteVariantCompressor.Editor.SVCInspectorGUI").GetMethod("DiffTexture", any).Invoke(null, new object[] { rawTex, drawnTex });
write("diff.png", diffTex.GetPixels32(), diffTex.width, diffTex.height);
UnityEngine.Object.DestroyImmediate(rawTex);
UnityEngine.Object.DestroyImmediate(drawnTex);
UnityEngine.Object.DestroyImmediate(diffTex);

// インデックス (圧縮後)
var it = new Texture2D(d.indexWidth, d.indexHeight, TextureFormat.RGBA32, false, true);
UnityEditor.EditorUtility.CompressTexture(it, SpriteVariantCompressor.Editor.SVCFormats.ToTextureFormat(settings.indexBlock), 0);
it.LoadRawTextureData(d.indexAstc ?? System.Convert.FromBase64String(d.indexAstcBase64));
var ip = it.GetPixels32();
UnityEngine.Object.DestroyImmediate(it);
for (int i = 0; i < ip.Length; i++) ip[i] = new Color32(ip[i].r, ip[i].r, ip[i].r, 255);
write("atlas.png", ip, d.indexWidth, d.indexHeight);

// パレット
var palPng = d.palettePng ?? System.Convert.FromBase64String(d.palettePngBase64);
var pa = new object[] { palPng, 0, 0 };
var pal = (Color32[])decode.Invoke(null, pa);
int pw = (int)pa[1], ph = (int)pa[2];
var bytes = new byte[pal.Length * 4];
for (int i = 0; i < pal.Length; i++) { bytes[i * 4] = pal[i].r; bytes[i * 4 + 1] = pal[i].g; bytes[i * 4 + 2] = pal[i].b; bytes[i * 4 + 3] = pal[i].a; }
System.IO.File.WriteAllBytes(System.IO.Path.Combine(outDir, "palettes.bin"), bytes);

// パレットを「位置を色で表した表」に差し替えて描くと、元画像の並びのインデックスになる
int G = d.gridSize;
for (int i = 0; i < pal.Length; i++)
    pal[i] = new Color32((byte)Mathf.RoundToInt(Mathf.Min(i % pw, G - 1) * 255f / (G - 1)), (byte)Mathf.RoundToInt(Mathf.Min(i / pw % pw, G - 1) * 255f / (G - 1)), 0, 255);
var pt = new Texture2D(pw, ph, TextureFormat.RGBA32, false);
pt.SetPixels32(pal);
d.palettePng = pt.EncodeToPNG();
UnityEngine.Object.DestroyImmediate(pt);
var ua = new object[] { d, 0, 1, 0, 0, false };
var uv = (Color32[])render.Invoke(null, ua);
write("uv.png", uv, (int)ua[3], (int)ua[4]);

var r = d.report;
var sb = new System.Text.StringBuilder();
sb.Append("{\"names\":[\"" + string.Join("\",\"", names.ToArray()) + "\"],\"grid\":" + G + ",\"paletteWidth\":" + pw + ",\"paletteHeight\":" + ph
    + ",\"atlas\":[" + d.indexWidth + "," + d.indexHeight + "],\"total\":" + r.TotalBytes + ",\"baseline\":" + r.BaselineTotal
    + ",\"baselineFormat\":\"" + r.baselineFormat + "\",\"index\":" + r.indexBytes + ",\"palette\":" + r.paletteBytes + ",\"other\":" + r.otherBytes
    + ",\"distribution\":" + r.DistributionTotal + ",\"baselineDistribution\":" + r.BaselineDistributionTotal
    + ",\"quality\":[" + string.Join(",", System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(r.psnr, v => v.ToString("F2")))) + "]"
    + ",\"baselineQuality\":[" + string.Join(",", System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(r.baselinePsnr, v => v.ToString("F2")))) + "]"
    + ",\"blocks\":[");
var blocks = (System.Array)agent.GetMethod("Blocks", any).Invoke(null, new object[] { d });
for (int i = 0; i < blocks.Length; i++) sb.Append((i > 0 ? "," : "") + JsonUtility.ToJson(blocks.GetValue(i)));
sb.Append("]}");
System.IO.File.WriteAllText(System.IO.Path.Combine(outDir, "data.json"), sb.ToString());
return "total=" + r.TotalBytes + " baseline=" + r.BaselineTotal + " index=" + r.indexBytes + " palette=" + r.paletteBytes + " other=" + r.otherBytes + " grid=" + G + " pal=" + pw + "x" + ph + " atlas=" + d.indexWidth + "x" + d.indexHeight + " blocks=" + blocks.Length + " sec=" + r.buildSeconds;
