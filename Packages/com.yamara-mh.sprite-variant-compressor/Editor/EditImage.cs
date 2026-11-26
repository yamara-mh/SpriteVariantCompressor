using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.U2D.Sprites;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 編集用の画像: .svcset (元画像が無くてもよい) から 1 色目を描いた普通の Sprite 画像 (&lt;名前&gt;_Edit.png) を書き出し、
    /// Sprite Editor・Skinning Editor・インポート設定で Physics Shape・ピボット・Pixels Per Unit・枠 (9 スライス)・Custom Outline・
    /// ボーンとウェイトを直して .svcset に取り込む。
    /// 取り込んだら編集用の画像は消してよい。
    /// 編集用の画像が残ったまま Play / ビルドするとエラーで知らせる (止めはしない)。
    /// </summary>
    public static class SpriteVariantEditImage
    {
        /// <summary>編集用の画像に付けるアセットラベル。</summary>
        public const string Label = "SpriteVariantCompressorEdit";

        public static string PathFor(string svcsetPath) =>
            $"{Path.GetDirectoryName(svcsetPath)?.Replace('\\', '/')}/{Path.GetFileNameWithoutExtension(svcsetPath)}_Edit.png";

        public static bool Exists(string svcsetPath) => File.Exists(PathFor(svcsetPath));

        /// <summary>残っている編集用の画像 (ラベルで探す)。</summary>
        public static string[] FindAll() =>
            AssetDatabase.FindAssets("l:" + Label).Select(AssetDatabase.GUIDToAssetPath).Where(p => !string.IsNullOrEmpty(p)).Distinct().ToArray();

        /// <summary>編集用の画像の範囲 (元画像の座標)。線対称なら反転側も含めた全体。</summary>
        static RectInt EditRect(SvcSetData d)
        {
            var ir = d.report.indexRect;
            if (!d.IsMirrored) return ir;
            int A = d.mirrorSum;
            if (d.mirrorAxis == 1)
            {
                int x0 = Math.Min(ir.xMin, A - (ir.xMax - 1)), x1 = Math.Max(ir.xMax, A - ir.xMin + 1);
                return new RectInt(x0, ir.y, x1 - x0, ir.height);
            }
            else
            {
                int y0 = Math.Min(ir.yMin, A - (ir.yMax - 1)), y1 = Math.Max(ir.yMax, A - ir.yMin + 1);
                return new RectInt(ir.x, y0, ir.width, y1 - y0);
            }
        }

        /// <summary>1 色目を描いた画像 (straight アルファ)。インデックスは圧縮前のもの、差分タイルは使わない。</summary>
        static Color32[] Render(SvcSetData d, RectInt e)
        {
            var ir = d.report.indexRect;
            var index = TextureUtil.DecodePng(d.indexPng, out int iw, out _);
            var palette = d.plain || d.palettePng == null ? null : TextureUtil.DecodePng(d.palettePng, out _, out _);
            var dice = SpriteVariantBuilder.DiceLayout.FromData(d);
            int Texel(int ox, int oy)
            {
                int wx = ox - ir.x, wy = oy - ir.y;
                if (wx < 0 || wy < 0 || wx >= ir.width || wy >= ir.height) return -1;
                return dice != null ? dice.WorkToAtlas(wx, wy) : wy * iw + wx;
            }

            int Row(int view) => d.IsMirrored && d.mirrorSharedPalette ? view / 2 : view;
            var px = new Color32[e.width * e.height];
            for (int y = 0; y < e.height; y++)
                for (int x = 0; x < e.width; x++)
                {
                    int ox = x + e.x, oy = y + e.y;
                    float r = 0, g = 0, b = 0, a = 0;
                    int t = Texel(ox, oy);
                    if (t >= 0) Quality.Recon(index[t], palette, d.gridSize, Row(0), out r, out g, out b, out a);
                    if (d.IsMirrored)
                    {
                        int mx = d.mirrorAxis == 1 ? d.mirrorSum - ox : ox, my = d.mirrorAxis == 2 ? d.mirrorSum - oy : oy;
                        int mc = d.mirrorAxis == 1 ? mx : my;
                        int mt = mc >= d.mirrorMin && mc <= d.mirrorMax ? Texel(mx, my) : -1;
                        if (mt >= 0)
                        {
                            Quality.Recon(index[mt], palette, d.gridSize, Row(1), out float r2, out float g2, out float b2, out float a2);
                            float k = 1 - a;
                            r += r2 * k;
                            g += g2 * k;
                            b += b2 * k;
                            a += a2 * k;
                        }
                    }

                    if (a > 1e-4f)
                        px[y * e.width + x] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(r / a * 255), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(g / a * 255), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(b / a * 255), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255), 0, 255));
                }

            return px;
        }

        /// <summary>編集用の画像を書き出す (今の Physics Shape・ピボットを設定した Sprite)。</summary>
        public static string Export(string svcsetPath)
        {
            var d = SvcSetFile.Read(svcsetPath);
            if (d.IsAddOn)
                throw new InvalidOperationException(SVCLoc.T("追加の色違いはベースのセットの形を使います。ベースのセットで編集してください。",
                    "Add-on sets use the base set's shape. Edit the base set instead."));
            if (d.indexPng == null) throw new InvalidOperationException(SVCLoc.T("インデックスがありません。作り直してください。", "No index. Rebuild the set."));
            var e = EditRect(d);
            var ir = d.report.indexRect;
            string path = PathFor(svcsetPath);
            var tex = new Texture2D(e.width, e.height, TextureFormat.RGBA32, false);
            tex.SetPixels32(Render(d, e));
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

            var ti = (TextureImporter)AssetImporter.GetAtPath(path);
            ti.textureType = TextureImporterType.Sprite;
            ti.spriteImportMode = SpriteImportMode.Single;
            ti.spritePixelsPerUnit = d.pixelsPerUnit;
            ti.alphaIsTransparency = true;
            ti.mipmapEnabled = false;
            ti.textureCompression = TextureImporterCompression.Uncompressed;
            var ts = new TextureImporterSettings();
            ti.ReadTextureSettings(ts);
            // Custom Outline を取り込んでいれば Tight (その形が使われる)。それ以外は Full Rect
            ts.spriteMeshType = d.meshFrom == "outline" ? SpriteMeshType.Tight : SpriteMeshType.FullRect;
            ts.spriteAlignment = (int)SpriteAlignment.Custom;
            var pivotPx = new Vector2(ir.x + d.pivot.x * ir.width - e.x, ir.y + d.pivot.y * ir.height - e.y);
            ts.spritePivot = new Vector2(pivotPx.x / e.width, pivotPx.y / e.height);
            if (d.spriteBorder != null && d.spriteBorder.Length == 4)
                ts.spriteBorder = new Vector4(d.spriteBorder[0] + ir.xMin - e.xMin, d.spriteBorder[1] + ir.yMin - e.yMin,
                    d.spriteBorder[2] + e.xMax - ir.xMax, d.spriteBorder[3] + e.yMax - ir.yMax);
            ti.SetTextureSettings(ts);
            ti.userData = AssetDatabase.AssetPathToGUID(svcsetPath);
            ti.SaveAndReimport();

            // Physics Shape (Sprite Editor の座標は範囲の中心が原点)
            var shift = new Vector2(ir.x - e.x - e.width * 0.5f, ir.y - e.y - e.height * 0.5f);
            var shapes = SpriteVariantBuilder.GetPhysicsShape(d).Where(p => p.Length >= 3).Select(p => p.Select(v => v + shift).ToArray()).ToList();
            if (shapes.Count > 0 || d.meshFrom != null)
            {
                var factory = new SpriteDataProviderFactories();
                factory.Init();
                var dp = factory.GetSpriteEditorDataProviderFromObject(ti);
                dp.InitSpriteEditorDataProvider();
                var rects = dp.GetSpriteRects();
                if (rects != null && rects.Length > 0)
                {
                    if (shapes.Count > 0) dp.GetDataProvider<ISpritePhysicsOutlineDataProvider>()?.SetOutlines(rects[0].spriteID, shapes);
                    // Custom Outline / Skinning のメッシュ・ボーンも書き戻す
                    CustomMesh.ExportTo(d, dp, rects[0].spriteID, e);
                    dp.Apply();
                }

                ti.SaveAndReimport();
            }

            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            AssetDatabase.SetLabels(asset, new[] { Label });
            return path;
        }

        /// <summary>
        /// 編集用の画像の Physics Shape・ピボット・Pixels Per Unit・枠 (9 スライス)・Custom Outline・Skinning (メッシュ・ボーン・ウェイト)
        /// を .svcset に取り込む。
        /// </summary>
        public static void Import(string svcsetPath)
        {
            string path = PathFor(svcsetPath);
            var sprite = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().FirstOrDefault();
            if (sprite == null) throw new InvalidOperationException(SVCLoc.T("編集用の画像 (Sprite) が見つかりません: ", "Edit image (Sprite) not found: ") + path);
            var d = SvcSetFile.Read(svcsetPath);
            var e = EditRect(d);
            var ir = d.report.indexRect;
            float scale = e.width / Mathf.Max(1f, sprite.rect.width); // 編集用の画像が縮小インポートされていても合わせる
            var origin = sprite.pivot; // Sprite の範囲の左下からのピボット (画素)
            var shapes = new List<Vector2[]>();
            var pts = new List<Vector2>();
            for (int i = 0; i < sprite.GetPhysicsShapeCount(); i++)
            {
                pts.Clear();
                sprite.GetPhysicsShape(i, pts);
                if (pts.Count < 3) continue;
                shapes.Add(pts.Select(v => (v * sprite.pixelsPerUnit + origin) * scale + new Vector2(e.x - ir.x, e.y - ir.y)).ToArray());
            }

            SpriteVariantBuilder.SetPhysicsShape(d, shapes, "edit");
            var pivotOrig = sprite.pivot * scale + new Vector2(e.x, e.y);
            var pv = new Vector2((pivotOrig.x - ir.x) / ir.width, (pivotOrig.y - ir.y) / ir.height);
            if (d.mirrorAxis == 1) pv.x = d.pivot.x; // 線対称: 対称線の方向はピボットを対称線から動かさない
            if (d.mirrorAxis == 2) pv.y = d.pivot.y;
            if ((pv - d.pivot).sqrMagnitude > 1e-8f)
            {
                d.pivot = pv;
                d.pivotEdited = true;
            }

            // Pixels Per Unit (編集用の画像が縮小インポートされていれば、その分を戻す)
            float ppu = sprite.pixelsPerUnit * scale;
            if (Mathf.Abs(ppu - d.pixelsPerUnit) > 1e-4f)
            {
                d.pixelsPerUnit = ppu;
                d.ppuEdited = true;
            }

            // 9 スライスの枠 (左, 下, 右, 上)。編集用の画像の範囲 → 切り取った範囲
            var bd = sprite.border * scale;
            var nb = new[]
            {
                Math.Max(0, bd.x - (ir.xMin - e.xMin)), Math.Max(0, bd.y - (ir.yMin - e.yMin)),
                Math.Max(0, bd.z - (e.xMax - ir.xMax)), Math.Max(0, bd.w - (e.yMax - ir.yMax)),
            };
            bool hadBorder = d.spriteBorder != null && d.spriteBorder.Length == 4;
            if (!hadBorder ? nb.Any(v => v > 0) : !nb.SequenceEqual(d.spriteBorder))
            {
                d.spriteBorder = nb;
                d.borderEdited = true;
            }

            // Custom Outline / Skinning Editor のメッシュ・ボーン (無ければ消して、ブロックの四角形で描く)
            var ti = (TextureImporter)AssetImporter.GetAtPath(path);
            var factory = new SpriteDataProviderFactories();
            factory.Init();
            var dp = factory.GetSpriteEditorDataProviderFromObject(ti);
            dp.InitSpriteEditorDataProvider();
            var rects = dp.GetSpriteRects();
            if (rects != null && rects.Length > 0) CustomMesh.Capture(d, sprite, dp, rects[0].spriteID, e, scale);
            SpriteVariantBuilder.RefreshMeshStats(d);

            SvcSetFile.Write(svcsetPath, d);
            AssetDatabase.ImportAsset(svcsetPath, ImportAssetOptions.ForceUpdate);
        }

        public static void Delete(string svcsetPath)
        {
            string path = PathFor(svcsetPath);
            if (File.Exists(path)) AssetDatabase.DeleteAsset(path);
        }

        /// <summary>編集用の画像が残っていたらエラーで知らせる (止めない)。</summary>
        internal static void Warn(string when)
        {
            foreach (var p in FindAll())
                Debug.LogError(SVCLoc.T($"[SpriteVariantCompressor] 編集用の画像が残っています ({when})。.svcset のインスペクタで取り込んでから削除してください: {p}",
                    $"[SpriteVariantCompressor] An edit image is left over ({when}). Import it from the .svcset inspector and then delete it: {p}"),
                    AssetDatabase.LoadMainAssetAtPath(p));
        }
    }

    [InitializeOnLoad]
    static class SpriteVariantEditImagePlayCheck
    {
        static SpriteVariantEditImagePlayCheck()
        {
            EditorApplication.playModeStateChanged += s =>
            {
                // Play に入ったあとに出す (「Play 時にクリア」で消されないように)
                if (s == PlayModeStateChange.EnteredPlayMode) SpriteVariantEditImage.Warn("Play");
            };
        }
    }

    sealed class SpriteVariantEditImageBuildCheck : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;
        public void OnPreprocessBuild(BuildReport report) => SpriteVariantEditImage.Warn("Build");
    }

    /// <summary>
    /// .svcset を作り直したら、シーンの SpriteVariantRenderer を設定し直す
    /// (Renderer Shader User Value が使えない版では、表示用のマテリアルを実行時に作っているため)。
    /// </summary>
    sealed class SpriteVariantSetReapply : AssetPostprocessor
    {
        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (!imported.Any(p => p.EndsWith(".svcset", StringComparison.OrdinalIgnoreCase))) return;
            EditorApplication.delayCall += () =>
            {
                foreach (var r in UnityEngine.Object.FindObjectsByType<SpriteVariantRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    if (r != null) r.Apply();
            };
        }
    }
}
