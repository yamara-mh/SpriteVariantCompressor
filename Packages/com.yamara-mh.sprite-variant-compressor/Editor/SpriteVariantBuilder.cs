using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SpriteVariantCompressor.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 色違い画像群から「共通インデックス画像 + バリアント別 2D パレット」を生成する。
    ///
    /// 1. 全バリアントの (乗算済み) RGBA を連結した 4K 次元ベクトルを画素ごとに作る
    /// 2. G×G の SOM でそのベクトル群を 2 次元に埋め込み、各画素を連続座標 (u,v) に射影
    /// 3. 座標マップを平滑化 (ASTC で崩れにくくする)
    /// 4. インデックス画像 (RGB=u, A=v) を ASTC で実際に圧縮・展開し、
    ///    展開後の座標で最もよく元画像を再現するようにパレットを最小二乗で解き直す
    /// </summary>
    public static class SpriteVariantBuilder
    {
        public const int OverlayTileSize = 16;
        public const int MaxOverlayTiles = 255;

        public sealed class Result
        {
            public SpriteVariantSet set;
            public string log;
        }

        public static Result Build(IList<Texture2D> sources, string outputFolder, string setName,
            SpriteVariantBuildSettings settings, IList<string> variantNames = null)
        {
            if (sources == null || sources.Count == 0) throw new ArgumentException("元画像がありません");
            if (sources.Any(s => s == null)) throw new ArgumentException("元画像に空の要素があります");
            if (string.IsNullOrEmpty(setName)) throw new ArgumentException("名前が空です");
            if (!AssetDatabase.IsValidFolder(outputFolder)) throw new ArgumentException("出力フォルダが存在しません: " + outputFolder);

            settings = settings ?? new SpriteVariantBuildSettings();
            int G = Mathf.Clamp(settings.gridSize, 4, 128);
            int K = sources.Count;
            int D = 4 * K;
            var log = new System.Text.StringBuilder();
            var sw = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                // ---------------------------------------------------------- read
                Progress("元画像を読み込み中", 0.02f);
                var src = new Color32[K][];
                int W = 0, H = 0;
                for (int k = 0; k < K; k++)
                {
                    src[k] = TextureUtil.ReadSourcePixels(sources[k], out int w, out int h);
                    if (k == 0)
                    {
                        W = w;
                        H = h;
                    }
                    else if (w != W || h != H)
                    {
                        throw new InvalidOperationException(
                            $"画像サイズが一致しません: {sources[0].name} {W}x{H} / {sources[k].name} {w}x{h}");
                    }
                }

                // ---------------------------------------------------------- crop
                RectInt crop = new RectInt(0, 0, W, H);
                if (settings.cropToContent)
                {
                    int minX = W, minY = H, maxX = -1, maxY = -1;
                    for (int y = 0; y < H; y++)
                        for (int x = 0; x < W; x++)
                        {
                            int i = y * W + x;
                            bool any = false;
                            for (int k = 0; k < K && !any; k++) any = src[k][i].a > 0;
                            if (!any) continue;
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        }

                    if (maxX < 0) throw new InvalidOperationException("全画素が透明です");
                    // バイリニア用に 1px 余白
                    minX = Math.Max(0, minX - 1);
                    minY = Math.Max(0, minY - 1);
                    maxX = Math.Min(W - 1, maxX + 1);
                    maxY = Math.Min(H - 1, maxY + 1);
                    crop = new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
                }

                int cw = crop.width, ch = crop.height, N = cw * ch;

                // ---------------------------------------------------------- features
                var X = new float[N * D];
                var opaque = new List<int>(N);
                bool anyTransparent = false;
                for (int y = 0; y < ch; y++)
                    for (int x = 0; x < cw; x++)
                    {
                        int p = y * cw + x;
                        int si = (y + crop.y) * W + (x + crop.x);
                        bool any = false;
                        for (int k = 0; k < K; k++)
                        {
                            var c = src[k][si];
                            float a = c.a / 255f;
                            int o = p * D + k * 4;
                            X[o] = c.r / 255f * a;
                            X[o + 1] = c.g / 255f * a;
                            X[o + 2] = c.b / 255f * a;
                            X[o + 3] = a;
                            any |= c.a > 0;
                        }

                        if (any) opaque.Add(p);
                        else anyTransparent = true;
                    }

                // ---------------------------------------------------------- decorations (バリアント固有の装飾 → タイル)
                const int T = OverlayTileSize;
                int tilesX = (cw + T - 1) / T, tilesY = (ch + T - 1) / T;
                var tileSlot = new int[K * tilesX * tilesY]; // 0 = なし, それ以外 = アトラス内の番号 + 1
                var slots = new List<(int k, int tx, int ty)>();
                if (settings.detectDecorations && K >= 2)
                {
                    Progress("バリアント固有の装飾を検出中", 0.04f);
                    var masks = DecorationDetector.Detect(X, cw, ch, K, opaque, settings.decorationThreshold,
                        settings.decorationMinPixels, settings.decorationDilate, settings.seed);
                    var candidates = new List<(int k, int tx, int ty, int count)>();
                    for (int k = 0; k < K; k++)
                        for (int ty = 0; ty < tilesY; ty++)
                            for (int tx = 0; tx < tilesX; tx++)
                            {
                                int c = 0;
                                for (int y = ty * T; y < Math.Min(ch, ty * T + T); y++)
                                    for (int x = tx * T; x < Math.Min(cw, tx * T + T); x++)
                                        if (masks[k][y * cw + x]) c++;
                                if (c > 0) candidates.Add((k, tx, ty, c));
                            }

                    if (candidates.Count > MaxOverlayTiles)
                    {
                        Debug.LogWarning($"[SpriteVariantCompressor] 装飾タイルが多すぎるため {MaxOverlayTiles} 枚に制限します ({candidates.Count} 枚検出)。");
                        candidates = candidates.OrderByDescending(e => e.count).Take(MaxOverlayTiles).ToList();
                    }

                    foreach (var e in candidates.OrderBy(e2 => e2.k).ThenBy(e2 => e2.ty).ThenBy(e2 => e2.tx))
                    {
                        slots.Add((e.k, e.tx, e.ty));
                        tileSlot[(e.k * tilesY + e.ty) * tilesX + e.tx] = slots.Count;
                    }

                    log.AppendLine($"Decorations: {slots.Count} tiles ({sw.Elapsed.TotalSeconds:F1}s)");
                }

                // 装飾タイルに入る (画素, バリアント) は共通インデックスの学習から除外する
                float[] gw = null;
                if (slots.Count > 0)
                {
                    gw = new float[N * K];
                    for (int y = 0; y < ch; y++)
                        for (int x = 0; x < cw; x++)
                        {
                            int p = y * cw + x;
                            float sum = 0;
                            for (int k = 0; k < K; k++)
                            {
                                float wv = tileSlot[(k * tilesY + y / T) * tilesX + x / T] > 0 ? 0f : 1f;
                                gw[p * K + k] = wv;
                                sum += wv;
                            }

                            if (sum == 0)
                                for (int k = 0; k < K; k++) gw[p * K + k] = 1e-3f;
                        }
                }

                // ---------------------------------------------------------- SOM
                var rng = new System.Random(settings.seed);
                int S = Math.Min(opaque.Count, Math.Max(1000, settings.somSamples));
                // 部分 Fisher-Yates で無作為抽出
                var pool = opaque.ToArray();
                for (int i = 0; i < S; i++)
                {
                    int j = rng.Next(i, pool.Length);
                    (pool[i], pool[j]) = (pool[j], pool[i]);
                }

                int Z = anyTransparent ? Math.Max(1, Math.Min(2000, S / 20)) : 0;
                var train = new float[(S + Z) * D];
                for (int i = 0; i < S; i++) Array.Copy(X, pool[i] * D, train, i * D, D);
                float[] trainW = null;
                if (gw != null)
                {
                    trainW = new float[(S + Z) * K];
                    for (int i = 0; i < trainW.Length; i++) trainW[i] = 1f;
                    for (int i = 0; i < S; i++) Array.Copy(gw, pool[i] * K, trainW, i * K, K);
                }

                var som = SomEmbedding.Train(train, S + Z, D, G, settings.somIterations, settings.somFinalSigma,
                    t => Progress("パレット空間を学習中 (SOM)", 0.05f + 0.25f * t), trainW, K);
                log.AppendLine($"SOM: {sw.Elapsed.TotalSeconds:F1}s");

                // ---------------------------------------------------------- projection (重複画素はまとめる)
                Progress("画素を射影中", 0.32f);
                var uv = ProjectUnique(som, X, N, D, src, crop, W, gw);
                log.AppendLine($"Project: {sw.Elapsed.TotalSeconds:F1}s");

                // ---------------------------------------------------------- smoothing
                som.Smooth(X, cw, ch, uv, settings.smoothness, settings.smoothIterations,
                    t => Progress("座標マップを平滑化中", 0.45f + 0.2f * t), gw);
                log.AppendLine($"Smooth: {sw.Elapsed.TotalSeconds:F1}s");

                // ---------------------------------------------------------- index image
                var index = new Color32[N];
                float toByte = 255f / (G - 1);
                for (int p = 0; p < N; p++)
                {
                    byte u8 = (byte)Mathf.Clamp(Mathf.RoundToInt(uv[p * 2] * toByte), 0, 255);
                    byte v8 = (byte)Mathf.Clamp(Mathf.RoundToInt(uv[p * 2 + 1] * toByte), 0, 255);
                    index[p] = new Color32(u8, u8, u8, v8);
                }

                // ---------------------------------------------------------- compress -> decode -> palette refit
                Progress("インデックスを ASTC 圧縮して検証中", 0.68f);
                var fmt = TextureUtil.ToTextureFormat(settings.indexBlock);
                var decoded = TextureUtil.CompressAndDecode(index, cw, ch, fmt, settings.compressionQuality, out string err);
                bool usedDecoded = decoded != null;
                if (!usedDecoded)
                {
                    Debug.LogWarning("[SpriteVariantCompressor] ASTC の展開結果を取得できなかったため、圧縮前の座標でパレットを推定します: " + err);
                    decoded = index;
                }

                var uvDec = new float[N * 2];
                float toGrid = (G - 1) / 255f;
                for (int p = 0; p < N; p++)
                {
                    uvDec[p * 2] = decoded[p].r * toGrid;
                    uvDec[p * 2 + 1] = decoded[p].a * toGrid;
                }

                Progress("パレットを再推定中", 0.75f);
                var palettePx = new Color32[G * G * K];
                {
                    var xk = new float[N * 4];
                    var wk = new float[N];
                    var initK = new float[G * G * 4];
                    for (int k = 0; k < K; k++)
                    {
                        for (int p = 0; p < N; p++)
                        {
                            Array.Copy(X, p * D + k * 4, xk, p * 4, 4);
                            wk[p] = gw == null ? 1f : gw[p * K + k] + 1e-6f;
                        }

                        for (int i = 0; i < G * G; i++) Array.Copy(som.Nodes, i * D + k * 4, initK, i * 4, 4);
                        var pal = PaletteSolver.Solve(xk, N, 4, uvDec, G, initK, settings.paletteSmoothness, wk);
                        for (int i = 0; i < G * G; i++)
                            palettePx[k * G * G + i] = new Color32(ToByte(pal[i * 4]), ToByte(pal[i * 4 + 1]),
                                ToByte(pal[i * 4 + 2]), ToByte(pal[i * 4 + 3]));
                        Progress("パレットを再推定中", 0.75f + 0.03f * (k + 1) / K);
                    }
                }

                // ---------------------------------------------------------- overlay atlas (装飾タイル)
                Color32[] atlasPx = null, atlasDecoded = null, mapPx = null;
                int atlasCols = 0, atlasRows = 0;
                if (slots.Count > 0)
                {
                    atlasCols = Mathf.CeilToInt(Mathf.Sqrt(slots.Count));
                    atlasRows = (slots.Count + atlasCols - 1) / atlasCols;
                    int aw = atlasCols * T, ah = atlasRows * T;
                    atlasPx = new Color32[aw * ah];
                    for (int si = 0; si < slots.Count; si++)
                    {
                        var (k, tx, ty) = slots[si];
                        int cx = si % atlasCols, cy = si / atlasCols;
                        for (int y = 0; y < T; y++)
                            for (int x = 0; x < T; x++)
                            {
                                int sx = Math.Min(crop.x + tx * T + x, W - 1);
                                int sy = Math.Min(crop.y + ty * T + y, H - 1);
                                atlasPx[(cy * T + y) * aw + cx * T + x] = src[k][sy * W + sx];
                            }
                    }

                    var ofmt = TextureUtil.ToTextureFormat(settings.overlayBlock);
                    atlasDecoded = TextureUtil.CompressAndDecode(atlasPx, aw, ah, ofmt, settings.compressionQuality, out _) ?? atlasPx;

                    mapPx = new Color32[tilesX * tilesY * K];
                    for (int i = 0; i < mapPx.Length; i++)
                    {
                        byte v = (byte)tileSlot[i];
                        mapPx[i] = new Color32(v, v, v, 255);
                    }
                }

                var overlay = new OverlayInfo
                {
                    tileSize = T, tilesX = tilesX, tilesY = tilesY, cols = atlasCols,
                    slot = tileSlot, atlas = atlasDecoded,
                };

                // ---------------------------------------------------------- report (CPU で再構成して PSNR)
                Progress("品質を計測中", 0.8f);
                var report = new SpriteVariantReport
                {
                    sourceWidth = W,
                    sourceHeight = H,
                    indexRect = crop,
                    indexFormat = settings.indexBlock.ToString(),
                    indexBytes = TextureUtil.AstcBytes(cw, ch, settings.BlockSize),
                    paletteBytes = (long)G * G * K * 4,
                    baselineFormat = settings.baselineBlock.ToString(),
                    baselineBytesTotal = K * TextureUtil.AstcBytes(W, H, (int)settings.baselineBlock),
                    psnr = new float[K],
                    baselinePsnr = new float[K],
                    decodedIndexUsed = usedDecoded,
                    overlayTiles = slots.Count,
                    overlayBytes = slots.Count > 0
                        ? TextureUtil.AstcBytes(atlasCols * T, atlasRows * T, (int)settings.overlayBlock) + (long)tilesX * tilesY * K
                        : 0,
                };

                var baseFmt = TextureUtil.ToTextureFormat(settings.baselineBlock);
                for (int k = 0; k < K; k++)
                {
                    report.psnr[k] = Quality.PsnrReconstruction(src[k], W, H, crop, decoded, palettePx, G, k, overlay);
                    var b = TextureUtil.CompressAndDecode(src[k], W, H, baseFmt, settings.compressionQuality, out string berr);
                    report.baselinePsnr[k] = b != null ? Quality.PsnrStraight(src[k], b) : float.NaN;
                    if (b == null) Debug.LogWarning("[SpriteVariantCompressor] ベースライン計測に失敗: " + berr);
                    Progress("品質を計測中", 0.8f + 0.1f * (k + 1) / K);
                }

                report.notes = usedDecoded ? "" : "ASTC 展開結果を取得できず、圧縮前の座標で推定しました。";

                // ---------------------------------------------------------- write assets
                Progress("アセットを書き出し中", 0.92f);
                string indexPath = $"{outputFolder}/{setName}_Index.png";
                string palettePath = $"{outputFolder}/{setName}_Palette.png";
                string setPath = $"{outputFolder}/{setName}.asset";

                TextureUtil.WritePng(indexPath, index, cw, ch);
                TextureUtil.WritePng(palettePath, palettePx, G, G * K);
                AssetDatabase.ImportAsset(indexPath, ImportAssetOptions.ForceSynchronousImport);
                AssetDatabase.ImportAsset(palettePath, ImportAssetOptions.ForceSynchronousImport);

                string overlayPath = $"{outputFolder}/{setName}_Overlay.png";
                string overlayMapPath = $"{outputFolder}/{setName}_OverlayMap.png";
                if (slots.Count > 0)
                {
                    TextureUtil.WritePng(overlayPath, atlasPx, atlasCols * T, atlasRows * T);
                    TextureUtil.WritePng(overlayMapPath, mapPx, tilesX, tilesY * K);
                    AssetDatabase.ImportAsset(overlayPath, ImportAssetOptions.ForceSynchronousImport);
                    AssetDatabase.ImportAsset(overlayMapPath, ImportAssetOptions.ForceSynchronousImport);
                    ConfigureOverlayImporter(overlayPath, settings, Math.Max(atlasCols, atlasRows) * T);
                    ConfigureMapImporter(overlayMapPath, Math.Max(tilesX, tilesY * K));
                }
                else
                {
                    // 前回のビルドで作ったものが残っていれば消す
                    AssetDatabase.DeleteAsset(overlayPath);
                    AssetDatabase.DeleteAsset(overlayMapPath);
                }

                GetSpriteInfo(sources[0], W, H, out Vector2 pivotPx, out float ppu);
                var pivot = new Vector2((pivotPx.x - crop.x) / cw, (pivotPx.y - crop.y) / ch);
                ConfigureIndexImporter(indexPath, settings, ppu, pivot, Math.Max(cw, ch));
                ConfigurePaletteImporter(palettePath, Math.Max(G, G * K));

                var set = AssetDatabase.LoadAssetAtPath<SpriteVariantSet>(setPath);
                if (set == null)
                {
                    set = ScriptableObject.CreateInstance<SpriteVariantSet>();
                    AssetDatabase.CreateAsset(set, setPath);
                }

                set.sprite = AssetDatabase.LoadAssetAtPath<Sprite>(indexPath);
                set.palette = AssetDatabase.LoadAssetAtPath<Texture2D>(palettePath);
                set.gridSize = G;
                set.overlayAtlas = slots.Count > 0 ? AssetDatabase.LoadAssetAtPath<Texture2D>(overlayPath) : null;
                set.overlayMap = slots.Count > 0 ? AssetDatabase.LoadAssetAtPath<Texture2D>(overlayMapPath) : null;
                set.overlayTileSize = T;
                set.overlayTilesX = tilesX;
                set.overlayTilesY = tilesY;
                set.overlayColumns = atlasCols;
                set.variantNames = Enumerable.Range(0, K)
                    .Select(k => variantNames != null && k < variantNames.Count && !string.IsNullOrEmpty(variantNames[k])
                        ? variantNames[k]
                        : sources[k].name)
                    .ToArray();
                set.report = report;
                set.sourceGuids = sources.Select(s => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(s))).ToArray();
                set.buildSettingsJson = JsonUtility.ToJson(settings);

                UpdateMaterials(set);

                EditorUtility.SetDirty(set);
                AssetDatabase.SaveAssets();
                AssetDatabase.ImportAsset(setPath);

                log.AppendLine($"Total: {sw.Elapsed.TotalSeconds:F1}s");
                log.AppendLine(Describe(set));
                Debug.Log("[SpriteVariantCompressor] " + setName + "\n" + log);
                return new Result { set = set, log = log.ToString() };
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        public static string Describe(SpriteVariantSet set)
        {
            var r = set.report;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"容量: {r.TotalBytes:N0} B (インデックス {r.indexBytes:N0} + パレット {r.paletteBytes:N0} + 装飾タイル {r.overlayTiles} 枚 {r.overlayBytes:N0}) / " +
                          $"{r.baselineFormat}×{set.VariantCount} {r.baselineBytesTotal:N0} B = {r.SizeRatio * 100:F1}%");
            for (int k = 0; k < set.VariantCount; k++)
            {
                float a = k < r.psnr.Length ? r.psnr[k] : float.NaN;
                float b = k < r.baselinePsnr.Length ? r.baselinePsnr[k] : float.NaN;
                sb.AppendLine($"  {set.variantNames[k]}: PSNR {a:F2} dB  (元画像を {r.baselineFormat}: {b:F2} dB, 差 {a - b:+0.00;-0.00} dB)");
            }

            return sb.ToString();
        }

        static float[] ProjectUnique(SomEmbedding som, float[] X, int N, int D, Color32[][] src, RectInt crop, int W,
            float[] gw)
        {
            int K = src.Length;
            int cw = crop.width;

            int SrcIndex(int p) => (p / cw + crop.y) * W + (p % cw + crop.x);

            var dict = new Dictionary<ulong, int>(N / 2);
            var rep = new int[N];
            var uniques = new List<int>(N / 2);
            for (int p = 0; p < N; p++)
            {
                int si = SrcIndex(p);
                ulong h = 14695981039346656037UL;
                for (int k = 0; k < K; k++)
                {
                    var c = src[k][si];
                    // 完全透明は色に関係なく同一扱い
                    uint v = c.a == 0 ? 0u : (uint)(c.r | (c.g << 8) | (c.b << 16) | (c.a << 24));
                    h = (h ^ v) * 1099511628211UL;
                    if (gw != null && gw[p * K + k] < 1f) h = (h ^ (0x9E3779B97F4A7C15UL + (ulong)k)) * 1099511628211UL;
                }

                if (dict.TryGetValue(h, out int r) && SameTransparentAware(p, r))
                {
                    rep[p] = r;
                }
                else
                {
                    if (!dict.ContainsKey(h)) dict[h] = p;
                    rep[p] = p;
                    uniques.Add(p);
                }
            }

            bool SameTransparentAware(int p, int q)
            {
                int a = SrcIndex(p), b = SrcIndex(q);
                for (int k = 0; k < K; k++)
                {
                    var c1 = src[k][a];
                    var c2 = src[k][b];
                    if (gw != null && gw[p * K + k] != gw[q * K + k]) return false;
                    if (c1.a == 0 && c2.a == 0) continue;
                    if (c1.r != c2.r || c1.g != c2.g || c1.b != c2.b || c1.a != c2.a) return false;
                }

                return true;
            }

            int U = uniques.Count;
            var xu = new float[U * D];
            var wu = gw == null ? null : new float[U * K];
            var slot = new int[N];
            for (int i = 0; i < U; i++)
            {
                Array.Copy(X, uniques[i] * D, xu, i * D, D);
                if (wu != null) Array.Copy(gw, uniques[i] * K, wu, i * K, K);
                slot[uniques[i]] = i;
            }

            var uvu = new float[U * 2];
            som.Project(xu, U, uvu, null, wu);

            var uv = new float[N * 2];
            for (int p = 0; p < N; p++)
            {
                int s = slot[rep[p]];
                uv[p * 2] = uvu[s * 2];
                uv[p * 2 + 1] = uvu[s * 2 + 1];
            }

            return uv;
        }

        static byte ToByte(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        static void Progress(string msg, float t)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Sprite Variant Compressor", msg, t))
                throw new OperationCanceledException("キャンセルされました");
        }

        static void GetSpriteInfo(Texture2D source, int W, int H, out Vector2 pivotPx, out float ppu)
        {
            pivotPx = new Vector2(W * 0.5f, H * 0.5f);
            ppu = 100f;
            string path = AssetDatabase.GetAssetPath(source);
            var sprite = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().FirstOrDefault();
            if (sprite == null) return;
            var rect = sprite.rect;
            float scaleX = W / (float)Mathf.Max(1, source.width);
            float scaleY = H / (float)Mathf.Max(1, source.height);
            pivotPx = new Vector2((rect.x + sprite.pivot.x) * scaleX, (rect.y + sprite.pivot.y) * scaleY);
            ppu = sprite.pixelsPerUnit * scaleX;
        }

        static void ConfigureIndexImporter(string path, SpriteVariantBuildSettings settings, float ppu, Vector2 pivot, int maxDim)
        {
            var ti = (TextureImporter)AssetImporter.GetAtPath(path);
            ti.textureType = TextureImporterType.Sprite;
            ti.spriteImportMode = SpriteImportMode.Single;
            ti.spritePixelsPerUnit = ppu;
            ti.sRGBTexture = false;
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = false;
            ti.mipmapEnabled = false;
            ti.filterMode = FilterMode.Point;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.isReadable = false;

            var ts = new TextureImporterSettings();
            ti.ReadTextureSettings(ts);
            ts.spriteMeshType = SpriteMeshType.FullRect;
            ts.spriteAlignment = (int)SpriteAlignment.Custom;
            ts.spritePivot = pivot;
            ts.spriteGenerateFallbackPhysicsShape = false;
            ts.spriteExtrude = 0;
            ti.SetTextureSettings(ts);

            int maxSize = MaxSize(maxDim);
            var def = ti.GetDefaultPlatformTextureSettings();
            def.textureCompression = TextureImporterCompression.Uncompressed;
            def.maxTextureSize = maxSize;
            ti.SetPlatformTextureSettings(def);

            var astc = TextureUtil.ToImporterFormat(settings.indexBlock);
            foreach (var platform in new[] { "Android", "iPhone" })
            {
                ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings
                {
                    name = platform,
                    overridden = true,
                    format = astc,
                    maxTextureSize = maxSize,
                    compressionQuality = settings.compressionQuality,
                    textureCompression = TextureImporterCompression.Compressed,
                });
            }

            ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings
            {
                name = "Standalone",
                overridden = settings.standaloneUseBC7,
                format = TextureImporterFormat.BC7,
                maxTextureSize = maxSize,
                compressionQuality = settings.compressionQuality,
                textureCompression = TextureImporterCompression.CompressedHQ,
            });

            ti.SaveAndReimport();
        }

        static void ConfigurePaletteImporter(string path, int maxDim)
        {
            var ti = (TextureImporter)AssetImporter.GetAtPath(path);
            ti.textureType = TextureImporterType.Default;
            ti.sRGBTexture = false;
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = false;
            ti.mipmapEnabled = false;
            ti.filterMode = FilterMode.Bilinear;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.isReadable = false;

            int maxSize = MaxSize(maxDim);
            var def = ti.GetDefaultPlatformTextureSettings();
            def.textureCompression = TextureImporterCompression.Uncompressed;
            def.format = TextureImporterFormat.RGBA32;
            def.maxTextureSize = maxSize;
            ti.SetPlatformTextureSettings(def);
            foreach (var platform in new[] { "Android", "iPhone", "Standalone", "WebGL" })
            {
                ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings
                {
                    name = platform,
                    overridden = true,
                    format = TextureImporterFormat.RGBA32,
                    maxTextureSize = maxSize,
                    textureCompression = TextureImporterCompression.Uncompressed,
                });
            }

            ti.SaveAndReimport();
        }

        static void ConfigureOverlayImporter(string path, SpriteVariantBuildSettings settings, int maxDim)
        {
            var ti = (TextureImporter)AssetImporter.GetAtPath(path);
            ti.textureType = TextureImporterType.Default;
            ti.sRGBTexture = false; // シェーダー側でパレットと同じ扱い (ガンマ値) にする
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = false;
            ti.mipmapEnabled = false;
            ti.filterMode = FilterMode.Point;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.isReadable = false;

            int maxSize = MaxSize(maxDim);
            var def = ti.GetDefaultPlatformTextureSettings();
            def.textureCompression = TextureImporterCompression.Uncompressed;
            def.maxTextureSize = maxSize;
            ti.SetPlatformTextureSettings(def);
            var astc = TextureUtil.ToImporterFormat(settings.overlayBlock);
            foreach (var platform in new[] { "Android", "iPhone" })
            {
                ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings
                {
                    name = platform, overridden = true, format = astc, maxTextureSize = maxSize,
                    compressionQuality = settings.compressionQuality,
                    textureCompression = TextureImporterCompression.Compressed,
                });
            }

            ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings
            {
                name = "Standalone", overridden = settings.standaloneUseBC7, format = TextureImporterFormat.BC7,
                maxTextureSize = maxSize, compressionQuality = settings.compressionQuality,
                textureCompression = TextureImporterCompression.CompressedHQ,
            });
            ti.SaveAndReimport();
        }

        static void ConfigureMapImporter(string path, int maxDim)
        {
            var ti = (TextureImporter)AssetImporter.GetAtPath(path);
            ti.textureType = TextureImporterType.SingleChannel;
            var ts = new TextureImporterSettings();
            ti.ReadTextureSettings(ts);
            ts.singleChannelComponent = TextureImporterSingleChannelComponent.Red;
            ti.SetTextureSettings(ts);
            ti.sRGBTexture = false;
            ti.mipmapEnabled = false;
            ti.filterMode = FilterMode.Point;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.isReadable = false;

            int maxSize = MaxSize(maxDim);
            var def = ti.GetDefaultPlatformTextureSettings();
            def.textureCompression = TextureImporterCompression.Uncompressed;
            def.format = TextureImporterFormat.R8;
            def.maxTextureSize = maxSize;
            ti.SetPlatformTextureSettings(def);
            foreach (var platform in new[] { "Android", "iPhone", "Standalone", "WebGL" })
            {
                ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings
                {
                    name = platform, overridden = true, format = TextureImporterFormat.R8, maxTextureSize = maxSize,
                    textureCompression = TextureImporterCompression.Uncompressed,
                });
            }

            ti.SaveAndReimport();
        }

        static int MaxSize(int dim)
        {
            int s = 32;
            while (s < dim && s < 16384) s *= 2;
            return Math.Max(s, 32);
        }

        /// <summary>
        /// セットのマテリアル (SpriteRenderer 用のバリアント別 + uGUI 用) を生成・更新する。
        /// 旧版で作ったアセットの移行にも使う。
        /// </summary>
        public static void UpdateMaterials(SpriteVariantSet set)
        {
            string setName = set.name;
            int K = Mathf.Max(1, set.VariantCount);
            set.spriteMaterial = EnsureMaterial(set, set.spriteMaterial, SpriteVariantSet.SpriteShaderName, VariantMaterialName(set, 0));
            set.uiMaterial = EnsureMaterial(set, set.uiMaterial, SpriteVariantSet.UIShaderName, setName + "_UI");
            set.ApplyTo(set.uiMaterial, 0);

            var old = set.spriteVariantMaterials ?? Array.Empty<Material>();
            var mats = new Material[K];
            mats[0] = set.spriteMaterial;
            for (int k = 1; k < K; k++)
            {
                var cur = k < old.Length && old[k] != set.spriteMaterial ? old[k] : null;
                mats[k] = EnsureMaterial(set, cur, SpriteVariantSet.SpriteShaderName, VariantMaterialName(set, k));
            }
            for (int k = 0; k < K; k++) set.ApplyTo(mats[k], k);

            // バリアント数が減ったときの余りを消す
            for (int k = K; k < old.Length; k++)
                if (old[k] != null && old[k] != set.spriteMaterial && AssetDatabase.IsSubAsset(old[k]))
                    UnityEngine.Object.DestroyImmediate(old[k], true);

            set.spriteVariantMaterials = mats;
            EditorUtility.SetDirty(set);
            foreach (var m in mats) EditorUtility.SetDirty(m);
            EditorUtility.SetDirty(set.uiMaterial);
        }

        static string VariantMaterialName(SpriteVariantSet set, int k)
        {
            string v = set.variantNames != null && k < set.variantNames.Length ? set.variantNames[k] : k.ToString();
            return $"{set.name}_Sprite_{k}_{v}";
        }

        static Material EnsureMaterial(SpriteVariantSet set, Material current, string shaderName, string name)
        {
            var shader = Shader.Find(shaderName);
            if (shader == null) throw new InvalidOperationException("シェーダーが見つかりません: " + shaderName);
            if (current != null)
            {
                current.shader = shader;
                current.name = name;
                return current;
            }

            var mat = new Material(shader) { name = name };
            AssetDatabase.AddObjectToAsset(mat, set);
            return mat;
        }
    }
}
