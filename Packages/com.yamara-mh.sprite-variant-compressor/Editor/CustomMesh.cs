using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.U2D.Sprites;
using UnityEngine;
using UnityEngine.U2D;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 描画用のメッシュ・ボーン (編集用の画像の Custom Outline / Skinning Editor) の取り込み・書き戻し・組み立て。
    /// 頂点は元画像の画素座標で持つので、作り直して切り取り範囲が変わっても位置がずれない。
    /// ボーン・バインドポーズは取り込んだときの Sprite の単位で持ち、Pixels Per Unit・ピボットが変わったら合わせる。
    /// </summary>
    static class CustomMesh
    {
        const int BoneStride = 13;

        // ------------------------------------------------------------------ 取り込み

        /// <summary>
        /// 編集用の画像から取り込む。Skinning Editor のメッシュがあれば "skin"、Custom Outline があれば "outline"、
        /// どちらも無ければメッシュは消す (ブロックの四角形だけで描く)。
        /// </summary>
        /// <param name="e">編集用の画像の範囲 (元画像の画素)。</param>
        /// <param name="scale">編集用の画像が縮小インポートされていたときの倍率 (元の画素 / 読み込んだ画素)。</param>
        /// <param name="editorScale">Sprite Editor のデータの座標の倍率 (0 なら scale と同じ)。</param>
        public static void Capture(SvcSetData d, Sprite sprite, ISpriteEditorDataProvider dp, GUID id, Rect e, float scale, float editorScale = 0)
        {
            if (editorScale <= 0) editorScale = scale;
            var meshDp = dp.GetDataProvider<ISpriteMeshDataProvider>();
            var boneDp = dp.GetDataProvider<ISpriteBoneDataProvider>();
            var outlineDp = dp.GetDataProvider<ISpriteOutlineDataProvider>();
            var skinVerts = meshDp?.GetVertices(id);
            var outlines = outlineDp?.GetOutlines(id);
            bool skin = skinVerts != null && skinVerts.Length >= 3;
            bool outline = !skin && outlines != null && outlines.Any(o => o != null && o.Length >= 3);

            Clear(d);
            if (!skin && !outline) return;

            // Sprite の単位 → 元画像の画素
            float ppuS = sprite.pixelsPerUnit;
            var pivotS = sprite.pivot;
            Vector2 ToOrig(Vector2 u) => (u * ppuS + pivotS) * scale + new Vector2(e.x, e.y);

            var v = sprite.vertices;
            var t = sprite.triangles;
            d.meshVerts = v.SelectMany(p => { var o = ToOrig(p); return new[] { o.x, o.y }; }).ToArray();
            d.meshTris = t.Select(i => (int)i).ToArray();
            d.meshFrom = skin ? "skin" : "outline";
            d.meshPpu = ppuS * scale;
            d.meshPivot = ToOrig(Vector2.zero);

            if (outline)
            {
                // Sprite Editor の座標は範囲の中心が原点
                var c = new Vector2(e.x + e.width * 0.5f, e.y + e.height * 0.5f);
                var polys = outlines.Where(o => o != null && o.Length >= 3).ToList();
                d.outlineCounts = polys.Select(o => o.Length).ToArray();
                d.outlinePts = polys.SelectMany(o => o).SelectMany(p => new[] { p.x * editorScale + c.x, p.y * editorScale + c.y }).ToArray();
            }

            if (skin)
            {
                // Skinning Editor のデータ (書き戻し用)。頂点は範囲の左下が原点の画素
                var idx = meshDp.GetIndices(id);
                var edges = meshDp.GetEdges(id);
                d.meshEdges = edges?.SelectMany(x => new[] { x.x, x.y }).ToArray();
                // Sprite の頂点は Skinning Editor の頂点と同じ並び (Unity がそのまま使う)。違えば書き戻しは Sprite の値で
                if (idx != null && skinVerts.Length == v.Length)
                {
                    d.meshVerts = skinVerts.SelectMany(p => new[] { p.position.x * editorScale + e.x, p.position.y * editorScale + e.y }).ToArray();
                    d.meshTris = idx.ToArray();
                }

                var eb = boneDp?.GetBones(id);
                if (eb != null && eb.Count > 0)
                {
                    WriteBones(eb.Select((b, i) =>
                    {
                        // 根の位置は元画像の画素座標にする
                        if (b.parentId < 0) b.position = new Vector3(b.position.x * editorScale + e.x, b.position.y * editorScale + e.y, b.position.z);
                        else b.position *= editorScale;
                        b.length *= editorScale;
                        return b;
                    }).ToList(), out d.editBoneNames, out d.editBoneGuids, out d.editBoneData);
                }

                // ウェイト: Skinning Editor の頂点のもの
                if (skinVerts.Length == d.meshVerts.Length / 2)
                {
                    d.meshWeights = new float[skinVerts.Length * 4];
                    d.meshBoneIdx = new int[skinVerts.Length * 4];
                    for (int i = 0; i < skinVerts.Length; i++)
                    {
                        var w = skinVerts[i].boneWeight;
                        d.meshWeights[i * 4] = w.weight0;
                        d.meshWeights[i * 4 + 1] = w.weight1;
                        d.meshWeights[i * 4 + 2] = w.weight2;
                        d.meshWeights[i * 4 + 3] = w.weight3;
                        d.meshBoneIdx[i * 4] = w.boneIndex0;
                        d.meshBoneIdx[i * 4 + 1] = w.boneIndex1;
                        d.meshBoneIdx[i * 4 + 2] = w.boneIndex2;
                        d.meshBoneIdx[i * 4 + 3] = w.boneIndex3;
                    }
                }

                // 実行時のボーン・バインドポーズ (Unity が作った Sprite のもの)
                var rb = sprite.GetBones();
                if (rb != null && rb.Length > 0)
                {
                    WriteBones(rb.ToList(), out d.boneNames, out d.boneGuids, out d.boneData);
                    var bp = sprite.GetBindPoses();
                    d.bindPoses = new float[bp.Length * 16];
                    for (int i = 0; i < bp.Length; i++)
                        for (int k = 0; k < 16; k++) d.bindPoses[i * 16 + k] = bp[i][k];
                }
            }
        }

        /// <summary>
        /// 元画像を先頭から見て、Skinning Editor のメッシュとボーンがある最初の 1 件を取り込む (useSkinning)。
        /// 座標は、縮小・位置ズレの補正をしたあとの「元画像の画素」に合わせる。
        /// </summary>
        public static void CaptureFromSources(SvcSetData d, IList<Texture2D> sources)
        {
            var factory = new SpriteDataProviderFactories();
            factory.Init();
            for (int k = 0; k < sources.Count; k++)
            {
                string path = AssetDatabase.GetAssetPath(sources[k]);
                var importer = AssetImporter.GetAtPath(path);
                var dp = importer != null ? factory.GetSpriteEditorDataProviderFromObject(importer) : null;
                if (dp == null) continue;
                dp.InitSpriteEditorDataProvider();
                var meshDp = dp.GetDataProvider<ISpriteMeshDataProvider>();
                var boneDp = dp.GetDataProvider<ISpriteBoneDataProvider>();
                if (meshDp == null || boneDp == null) continue;
                foreach (var rect in dp.GetSpriteRects() ?? Array.Empty<SpriteRect>())
                {
                    if ((meshDp.GetVertices(rect.spriteID)?.Length ?? 0) < 3 || (boneDp.GetBones(rect.spriteID)?.Count ?? 0) == 0) continue;
                    var sprite = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().FirstOrDefault(s => s.name == rect.name);
                    if (sprite == null) continue;
                    var r = d.report;
                    bool aligned = r.alignSourceWidth > 0 && r.alignOffsets != null && r.alignOffsets.Length >= k * 2 + 2;
                    float width = aligned ? r.alignSourceWidth : r.sourceWidth; // 縮小したあとの、元画像 1 枚の幅
                    float scale = width / Mathf.Max(1, sources[k].width), editorScale = scale;
                    if (importer is TextureImporter ti)
                    {
                        ti.GetSourceTextureWidthAndHeight(out int sw, out _);
                        editorScale = width / Mathf.Max(1, sw); // 縮小インポートしていても、Sprite Editor の座標は元のファイルの画素
                    }

                    var e = new Rect(sprite.rect.position * scale, sprite.rect.size * scale);
                    if (aligned) e.position += new Vector2(r.alignOffsets[k * 2], r.alignOffsets[k * 2 + 1]);
                    Capture(d, sprite, dp, rect.spriteID, e, scale, editorScale);
                    d.meshFromSource = true;
                    SpriteVariantBuilder.RefreshMeshStats(d);
                    r.notes = (string.IsNullOrEmpty(r.notes) ? "" : r.notes + "\n") + SVCLoc.T($"Skinning: 「{sources[k].name}」のメッシュ (頂点 {d.meshVerts.Length / 2})・ボーン {d.boneNames?.Length ?? 0} 本を使いました。",
                        $"Skinning: used the mesh ({d.meshVerts.Length / 2} vertices) and {d.boneNames?.Length ?? 0} bones of \"{sources[k].name}\".");
                    return;
                }
            }

            d.report.notes = (string.IsNullOrEmpty(d.report.notes) ? "" : d.report.notes + "\n") + SVCLoc.T("Skinning: Skinning Editor のデータがある元画像が見つかりませんでした。", "Skinning: no source image has Skinning Editor data.");
        }

        public static void Clear(SvcSetData d)
        {
            d.meshFromSource = false;
            d.meshFrom = null;
            d.meshVerts = null;
            d.meshTris = null;
            d.meshWeights = null;
            d.meshBoneIdx = null;
            d.boneNames = d.boneGuids = null;
            d.boneData = null;
            d.bindPoses = null;
            d.outlinePts = null;
            d.outlineCounts = null;
            d.meshEdges = null;
            d.editBoneNames = d.editBoneGuids = null;
            d.editBoneData = null;
        }

        /// <summary>作り直すとき、取り込んだメッシュ・ボーンを引き継ぐ (元画像の座標なので、そのまま使える)。</summary>
        public static void CopyTo(SvcSetData from, SvcSetData to)
        {
            to.meshFrom = from.meshFrom;
            to.meshVerts = from.meshVerts;
            to.meshTris = from.meshTris;
            to.meshWeights = from.meshWeights;
            to.meshBoneIdx = from.meshBoneIdx;
            to.boneNames = from.boneNames;
            to.boneGuids = from.boneGuids;
            to.boneData = from.boneData;
            to.bindPoses = from.bindPoses;
            to.meshPpu = from.meshPpu;
            to.meshPivot = from.meshPivot;
            to.outlinePts = from.outlinePts;
            to.outlineCounts = from.outlineCounts;
            to.meshEdges = from.meshEdges;
            to.editBoneNames = from.editBoneNames;
            to.editBoneGuids = from.editBoneGuids;
            to.editBoneData = from.editBoneData;
        }

        /// <summary>メッシュ・輪郭・ボーンの位置 (元画像の画素座標) をずらす (位置ズレの補正で余白が変わったとき)。</summary>
        public static void Shift(SvcSetData d, Vector2Int s)
        {
            void Add(float[] a, int stride)
            {
                if (a == null) return;
                for (int i = 0; i + 1 < a.Length; i += stride)
                {
                    a[i] += s.x;
                    a[i + 1] += s.y;
                }
            }

            d.meshVerts = d.meshVerts?.ToArray();
            d.outlinePts = d.outlinePts?.ToArray();
            Add(d.meshVerts, 2);
            Add(d.outlinePts, 2);
            d.meshPivot += (Vector2)s;
            if (d.editBoneData != null)
            {
                d.editBoneData = d.editBoneData.ToArray();
                for (int i = 0; i + BoneStride <= d.editBoneData.Length; i += BoneStride)
                    if (d.editBoneData[i + 8] < 0)
                    {
                        d.editBoneData[i] += s.x;
                        d.editBoneData[i + 1] += s.y;
                    }
            }
        }

        // ------------------------------------------------------------------ 書き戻し (編集用の画像を書き出すとき)

        public static void ExportTo(SvcSetData d, ISpriteEditorDataProvider dp, GUID id, RectInt e)
        {
            if (d.meshFrom == "outline" && d.outlinePts != null && d.outlineCounts != null)
            {
                var c = new Vector2(e.x + e.width * 0.5f, e.y + e.height * 0.5f);
                var polys = new List<Vector2[]>();
                int at = 0;
                foreach (int n in d.outlineCounts)
                {
                    var poly = new Vector2[n];
                    for (int i = 0; i < n; i++, at++) poly[i] = new Vector2(d.outlinePts[at * 2] - c.x, d.outlinePts[at * 2 + 1] - c.y);
                    polys.Add(poly);
                }

                dp.GetDataProvider<ISpriteOutlineDataProvider>()?.SetOutlines(id, polys);
            }

            if (d.meshFrom == "skin" && d.HasCustomMesh)
            {
                var meshDp = dp.GetDataProvider<ISpriteMeshDataProvider>();
                if (meshDp != null)
                {
                    int n = d.meshVerts.Length / 2;
                    var verts = new Vertex2DMetaData[n];
                    for (int i = 0; i < n; i++)
                    {
                        verts[i].position = new Vector2(d.meshVerts[i * 2] - e.x, d.meshVerts[i * 2 + 1] - e.y);
                        if (d.meshWeights != null && d.meshWeights.Length >= (i + 1) * 4)
                            verts[i].boneWeight = new BoneWeight
                            {
                                weight0 = d.meshWeights[i * 4], weight1 = d.meshWeights[i * 4 + 1],
                                weight2 = d.meshWeights[i * 4 + 2], weight3 = d.meshWeights[i * 4 + 3],
                                boneIndex0 = d.meshBoneIdx[i * 4], boneIndex1 = d.meshBoneIdx[i * 4 + 1],
                                boneIndex2 = d.meshBoneIdx[i * 4 + 2], boneIndex3 = d.meshBoneIdx[i * 4 + 3],
                            };
                    }

                    meshDp.SetVertices(id, verts);
                    meshDp.SetIndices(id, d.meshTris);
                    if (d.meshEdges != null)
                        meshDp.SetEdges(id, Enumerable.Range(0, d.meshEdges.Length / 2).Select(i => new Vector2Int(d.meshEdges[i * 2], d.meshEdges[i * 2 + 1])).ToArray());
                }

                var bones = ReadBones(d.editBoneNames, d.editBoneGuids, d.editBoneData);
                if (bones.Count > 0)
                {
                    for (int i = 0; i < bones.Count; i++)
                    {
                        var b = bones[i];
                        if (b.parentId < 0) b.position = new Vector3(b.position.x - e.x, b.position.y - e.y, b.position.z);
                        bones[i] = b;
                    }

                    dp.GetDataProvider<ISpriteBoneDataProvider>()?.SetBones(id, bones);
                }
            }
        }

        // ------------------------------------------------------------------ 組み立て

        /// <summary>
        /// 描くメッシュを作る: メッシュの三角形をブロックの四角形 (rect, 作業用の画像の画素) で切り、UV はブロックの中の位置。
        /// メッシュが無ければブロックの四角形そのもの。
        /// </summary>
        /// <param name="quads">(x0, y0, x1, y1, 区間の番号) の列 (DicedSprite.ForEachQuad と同じ)。</param>
        public static void Build(SvcSetData d, List<(float x0, float y0, float x1, float y1, int r)> quads, int[] rects,
            List<Vector2> pos, List<Vector2> atlasPx, List<int> idx, List<BoneWeight> weights, List<int> masks = null)
        {
            var ir = d.report.indexRect;
            int nv = d.meshVerts.Length / 2;
            var mv = new Vector2[nv];
            for (int i = 0; i < nv; i++) mv[i] = new Vector2(d.meshVerts[i * 2] - ir.x, d.meshVerts[i * 2 + 1] - ir.y);
            bool skinned = weights != null && d.meshWeights != null && d.meshWeights.Length >= nv * 4;
            var poly = new List<(Vector2 p, Vector3 bc)>();
            var tmp = new List<(Vector2 p, Vector3 bc)>();
            var pieces = new List<((Vector2 p, Vector3 bc)[] poly, int r, int i0, int i1, int i2)>();
            for (int ti = 0; ti + 2 < d.meshTris.Length; ti += 3)
            {
                int i0 = d.meshTris[ti], i1 = d.meshTris[ti + 1], i2 = d.meshTris[ti + 2];
                if (i0 >= nv || i1 >= nv || i2 >= nv) continue;
                Vector2 a = mv[i0], b = mv[i1], c = mv[i2];
                float minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                float minY = Mathf.Min(a.y, Mathf.Min(b.y, c.y)), maxY = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
                foreach (var q in quads)
                {
                    if (maxX <= q.x0 || minX >= q.x1 || maxY <= q.y0 || minY >= q.y1) continue;
                    poly.Clear();
                    poly.Add((a, new Vector3(1, 0, 0)));
                    poly.Add((b, new Vector3(0, 1, 0)));
                    poly.Add((c, new Vector3(0, 0, 1)));
                    Clip(poly, tmp, p => p.x - q.x0);
                    Clip(poly, tmp, p => q.x1 - p.x);
                    Clip(poly, tmp, p => p.y - q.y0);
                    Clip(poly, tmp, p => q.y1 - p.y);
                    if (poly.Count >= 3) pieces.Add((poly.ToArray(), q.r, i0, i1, i2));
                }
            }

            // ボーンで曲げるとき: となりのブロックの角が辺の途中にあると、曲げたときに隙間 (1 画素の穴) ができるので、その点で辺を分ける
            var bins = skinned ? new Dictionary<(int, int), List<Vector2>>() : null;
            if (skinned)
                foreach (var v in pieces.SelectMany(x => x.poly).Select(x => x.p))
                {
                    var key = (Mathf.FloorToInt(v.x / BinSize), Mathf.FloorToInt(v.y / BinSize));
                    if (!bins.TryGetValue(key, out var l)) bins[key] = l = new List<Vector2>();
                    if (!l.Any(o => (o - v).sqrMagnitude < 1e-6f)) l.Add(v);
                }

            foreach (var piece in pieces)
            {
                poly.Clear();
                poly.AddRange(piece.poly);
                bool split = skinned && SplitEdges(poly, tmp, bins);
                if (split)
                {
                    // 一直線に並ぶ点があるので、真ん中の点から扇形にする (面積 0 の三角形だけになる点を作らない)
                    var mid = (p: Vector2.zero, bc: Vector3.zero);
                    foreach (var (p, bc) in piece.poly) mid = (mid.p + p / piece.poly.Length, mid.bc + bc / piece.poly.Length);
                    poly.Insert(0, mid);
                    poly.Add(poly[1]);
                }

                if (pos.Count + poly.Count > ushort.MaxValue) continue;
                int v0 = pos.Count, count = split ? poly.Count - 1 : poly.Count;
                for (int i = 0; i < count; i++)
                {
                    var (p, bc) = poly[i];
                    pos.Add(p);
                    atlasPx.Add(SpriteVariantBuilder.DiceLayout.AtlasPointInset(rects, piece.r, p.x, p.y, d.edgeInset));
                    masks?.Add(d.diceMasks != null && piece.r < d.diceMasks.Length ? d.diceMasks[piece.r] : 0);
                    if (skinned) weights.Add(Blend(d, piece.i0, piece.i1, piece.i2, bc));
                }

                // 切った多角形は凸なので扇形に三角形にする (向きは元の三角形と同じ)
                for (int k = 1; k + 1 < poly.Count; k++)
                {
                    idx.Add(v0);
                    idx.Add(v0 + k);
                    idx.Add(v0 + (k + 1 < count ? k + 1 : split ? 1 : k + 1));
                }
            }
        }

        const float BinSize = 32f;

        /// <summary>辺の途中にほかの多角形の頂点があれば、そこに頂点を足す。足したら true。</summary>
        static bool SplitEdges(List<(Vector2 p, Vector3 bc)> poly, List<(Vector2 p, Vector3 bc)> tmp, Dictionary<(int, int), List<Vector2>> bins)
        {
            tmp.Clear();
            var on = new List<(float t, Vector2 p)>();
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[i];
                var b = poly[(i + 1) % poly.Count];
                tmp.Add(a);
                var ab = b.p - a.p;
                float len = ab.magnitude;
                if (len < 0.01f) continue;
                on.Clear();
                var lo = Vector2.Min(a.p, b.p);
                var hi = Vector2.Max(a.p, b.p);
                for (int y = Mathf.FloorToInt((lo.y - 0.01f) / BinSize); y <= Mathf.FloorToInt((hi.y + 0.01f) / BinSize); y++)
                    for (int x = Mathf.FloorToInt((lo.x - 0.01f) / BinSize); x <= Mathf.FloorToInt((hi.x + 0.01f) / BinSize); x++)
                    {
                        if (!bins.TryGetValue((x, y), out var l)) continue;
                        foreach (var v in l)
                        {
                            var av = v - a.p;
                            float along = Vector2.Dot(av, ab) / len, off = Mathf.Abs(av.x * ab.y - av.y * ab.x) / len;
                            if (off < 0.002f && along > 0.005f && along < len - 0.005f) on.Add((along / len, v));
                        }
                    }

                on.Sort((m, n) => m.t.CompareTo(n.t));
                float last = -1;
                foreach (var (t, v) in on)
                {
                    if ((t - last) * len < 0.005f) continue;
                    last = t;
                    tmp.Add((v, Vector3.Lerp(a.bc, b.bc, t)));
                }
            }

            if (tmp.Count == poly.Count) return false;
            poly.Clear();
            poly.AddRange(tmp);
            return true;
        }

        /// <summary>多角形を「f(p) ≥ 0」の側で切る (Sutherland–Hodgman)。重心座標も一緒に補間する。</summary>
        static void Clip(List<(Vector2 p, Vector3 bc)> poly, List<(Vector2 p, Vector3 bc)> tmp, Func<Vector2, float> f)
        {
            tmp.Clear();
            for (int i = 0; i < poly.Count; i++)
            {
                var cur = poly[i];
                var nxt = poly[(i + 1) % poly.Count];
                float fc = f(cur.p), fn = f(nxt.p);
                if (fc >= 0) tmp.Add(cur);
                if ((fc >= 0) != (fn >= 0))
                {
                    float t = fc / (fc - fn);
                    tmp.Add((Vector2.Lerp(cur.p, nxt.p, t), Vector3.Lerp(cur.bc, nxt.bc, t)));
                }
            }

            poly.Clear();
            poly.AddRange(tmp);
        }

        /// <summary>3 頂点のウェイトを重心座標で混ぜ、大きい順に 4 つ残す。</summary>
        static BoneWeight Blend(SvcSetData d, int i0, int i1, int i2, Vector3 bc)
        {
            var acc = new Dictionary<int, float>();
            void Add(int v, float k)
            {
                if (k <= 0) return;
                for (int j = 0; j < 4; j++)
                {
                    float w = d.meshWeights[v * 4 + j] * k;
                    if (w <= 0) continue;
                    int bi = d.meshBoneIdx[v * 4 + j];
                    acc[bi] = (acc.TryGetValue(bi, out float o) ? o : 0) + w;
                }
            }

            Add(i0, bc.x);
            Add(i1, bc.y);
            Add(i2, bc.z);
            var top = acc.OrderByDescending(kv => kv.Value).Take(4).ToArray();
            float sum = top.Sum(kv => kv.Value);
            if (sum <= 0) return new BoneWeight { weight0 = 1 };
            var r = new BoneWeight();
            for (int j = 0; j < top.Length; j++)
            {
                float w = top[j].Value / sum;
                switch (j)
                {
                    case 0: r.boneIndex0 = top[j].Key; r.weight0 = w; break;
                    case 1: r.boneIndex1 = top[j].Key; r.weight1 = w; break;
                    case 2: r.boneIndex2 = top[j].Key; r.weight2 = w; break;
                    default: r.boneIndex3 = top[j].Key; r.weight3 = w; break;
                }
            }

            return r;
        }

        /// <summary>
        /// 実行時のボーンとバインドポーズ。取り込んだときから Pixels Per Unit・ピボットが変わっていれば、
        /// 単位の座標を u' = a u + t (a = 取り込み時の PPU / 今の PPU、t = ピボットのずれ) で合わせる。
        /// </summary>
        public static bool RuntimeBones(SvcSetData d, out SpriteBone[] bones, out Matrix4x4[] bindPoses)
        {
            bones = null;
            bindPoses = null;
            if (!d.HasBones || d.bindPoses == null) return false;
            var ir = d.report.indexRect;
            float ppu = Mathf.Max(1e-3f, d.pixelsPerUnit);
            var pivot = new Vector2(ir.x + d.pivot.x * ir.width, ir.y + d.pivot.y * ir.height);
            float a = d.meshPpu > 0 ? d.meshPpu / ppu : 1f;
            var t = (Vector3)((d.meshPivot - pivot) / ppu);
            var list = ReadBones(d.boneNames, d.boneGuids, d.boneData);
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                b.position = b.parentId < 0 ? b.position * a + t : b.position * a;
                b.length *= a;
                list[i] = b;
            }

            bones = list.ToArray();
            int n = d.bindPoses.Length / 16;
            var inv = Matrix4x4.Scale(new Vector3(1f / a, 1f / a, 1)) * Matrix4x4.Translate(-t);
            bindPoses = new Matrix4x4[n];
            for (int i = 0; i < n; i++)
            {
                var m = new Matrix4x4();
                for (int k = 0; k < 16; k++) m[k] = d.bindPoses[i * 16 + k];
                bindPoses[i] = m * inv;
            }

            return true;
        }

        static void WriteBones(List<SpriteBone> bones, out string[] names, out string[] guids, out float[] data)
        {
            names = bones.Select(b => b.name).ToArray();
            guids = bones.Select(b => b.guid).ToArray();
            data = new float[bones.Count * BoneStride];
            for (int i = 0; i < bones.Count; i++)
            {
                var b = bones[i];
                int o = i * BoneStride;
                data[o] = b.position.x;
                data[o + 1] = b.position.y;
                data[o + 2] = b.position.z;
                data[o + 3] = b.rotation.x;
                data[o + 4] = b.rotation.y;
                data[o + 5] = b.rotation.z;
                data[o + 6] = b.rotation.w;
                data[o + 7] = b.length;
                data[o + 8] = b.parentId;
                Color c = b.color;
                data[o + 9] = c.r;
                data[o + 10] = c.g;
                data[o + 11] = c.b;
                data[o + 12] = c.a;
            }
        }

        static List<SpriteBone> ReadBones(string[] names, string[] guids, float[] data)
        {
            var list = new List<SpriteBone>();
            if (data == null) return list;
            int n = data.Length / BoneStride;
            for (int i = 0; i < n; i++)
            {
                int o = i * BoneStride;
                list.Add(new SpriteBone
                {
                    name = names != null && i < names.Length ? names[i] : "bone_" + i,
                    guid = guids != null && i < guids.Length ? guids[i] : "",
                    position = new Vector3(data[o], data[o + 1], data[o + 2]),
                    rotation = new Quaternion(data[o + 3], data[o + 4], data[o + 5], data[o + 6]),
                    length = data[o + 7],
                    parentId = (int)data[o + 8],
                    color = new Color(data[o + 9], data[o + 10], data[o + 11], data[o + 12]),
                });
            }

            return list;
        }
    }
}
