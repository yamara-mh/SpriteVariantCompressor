using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.U2D;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// インデックス画像を元の大きさのまま描く Sprite を作る (.svcset のサブアセット)。
    /// 区間 (帯ごとの不透明な範囲。上下左右 1px 広げたもの) ごとに四角形を置き、UV でインデックス画像の中の区間を指す
    /// (ダイシングしていればアトラスの中、していなければ同じ位置)。透明な所をなるべく描かないので GPU の負荷が下がる。
    /// Sprite の範囲 (rect) はアトラスの中で元の画像と同じ縦横比にとり、Pixels Per Unit をその分だけ変えるので、
    /// 大きさ・ピボットは元の画像と同じになる (Scale を変えずに SpriteRenderer で描ける)。
    /// </summary>
    static class DicedSprite
    {
        /// <summary>メッシュが覆う画素数 (作業用の画像の画素)。</summary>
        public static long CoveredPixels(SvcSetData d)
        {
            if (!d.HasCustomMesh)
            {
                double sum = 0;
                // 色違いごとのブロックは、色違い 0 で描くものだけ数える
                ForEachQuad(d, (x0, y0, x1, y1, r) =>
                {
                    if (SpriteVariantBuilder.DiceLayout.InMask(d.diceMasks != null && r < d.diceMasks.Length ? d.diceMasks[r] : 0, 0))
                        sum += (double)(x1 - x0) * (y1 - y0);
                });
                return (long)Math.Round(sum);
            }

            var g = Geometry(d, false);
            double area = 0;
            for (int i = 0; i + 2 < g.idx.Count; i += 3)
            {
                if (!SpriteVariantBuilder.DiceLayout.InMask(g.masks.Count > g.idx[i] ? d.MaskOfVertex(g.masks[g.idx[i]]) : 0, 0)) continue;
                Vector2 a = g.pos[g.idx[i]], b = g.pos[g.idx[i + 1]], c = g.pos[g.idx[i + 2]];
                area += Math.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * 0.5;
            }

            return (long)area;
        }

        /// <summary>頂点の数。</summary>
        public static int VertexCount(SvcSetData d) => d.HasCustomMesh ? Geometry(d, false).pos.Count : QuadCount(d) * 4;

        /// <summary>
        /// 描くメッシュ (作業用の画像の画素座標・アトラスの画素座標・三角形・ウェイト)。
        /// 取り込んだメッシュ (Custom Outline / Skinning) があれば、それをブロックの四角形で切ったもの、無ければブロックの四角形。
        /// </summary>
        public static (List<Vector2> pos, List<Vector2> atlas, List<int> idx, List<BoneWeight> weights, List<int> masks) Geometry(SvcSetData d, bool withWeights, int part = -1)
        {
            var quads = new List<(float x0, float y0, float x1, float y1, int r)>();
            ForEachQuad(d, (x0, y0, x1, y1, r) =>
            {
                foreach (int q in d.Windows(r)) quads.Add((x0, y0, x1, y1, q));
            }, part);
            // 下の行から順に、行の中は左から (ラスタ順)。となりの頂点どうしで同じ座標の値が近くに並び、
            // AssetBundle の LZ4 圧縮で頂点のデータが縮みやすくなる (見た目・描く負荷は変わらない)
            // カラーシフトの専用のブロックと、カラーパレットの使い回す色違い特有のブロックは、ほかの区間に重ねて描くので、あとに置く
            const int Index = (1 << SvcSetData.WindowShift) - 1;
            bool Own(int r) => d.IsOverlay(r & Index);
            quads.Sort((a, b) => Own(a.r) != Own(b.r) ? (Own(a.r) ? 1 : -1) : a.y0 != b.y0 ? a.y0.CompareTo(b.y0) : a.x0 != b.x0 ? a.x0.CompareTo(b.x0) : a.r.CompareTo(b.r));
            var rects = d.QuadRects;
            var pos = new List<Vector2>();
            var atlas = new List<Vector2>();
            var idx = new List<int>();
            var weights = withWeights && d.meshWeights != null ? new List<BoneWeight>() : null;
            var masks = new List<int>(); // 頂点ごとの描く色違い (色違いごとのブロック。0 = 全部)
            if (d.HasCustomMesh)
            {
                CustomMesh.Build(d, quads, rects, pos, atlas, idx, weights, masks);
                return (pos, atlas, idx, weights, masks);
            }

            foreach (var q in quads)
            {
                if (pos.Count + 4 > ushort.MaxValue) break;
                int v0 = pos.Count;
                foreach (var (x, y) in new[] { (q.x0, q.y0), (q.x1, q.y0), (q.x1, q.y1), (q.x0, q.y1) })
                {
                    pos.Add(new Vector2(x, y));
                    // 共有するブロックは、元のブロックを反転・回転した向きで指す
                    atlas.Add(SpriteVariantBuilder.DiceLayout.AtlasPointInset(rects, q.r & Index, x, y, d.edgeInset));
                    masks.Add(d.VertexMask(q.r));
                }

                idx.AddRange(new[] { v0, v0 + 2, v0 + 1, v0, v0 + 3, v0 + 2 });
            }

            return (pos, atlas, idx, null, masks);
        }

        /// <summary>四角形の数。</summary>
        public static int QuadCount(SvcSetData d)
        {
            int n = 0;
            ForEachQuad(d, (x0, y0, x1, y1, r) => n++);
            return n;
        }

        /// <summary>描く四角形ごとに (x0, y0, x1, y1, 区間の番号) を渡す (切り取った範囲の画素座標)。</summary>
        /// <remarks>
        /// 四角形は元画像の範囲で切る (範囲の外に広げた画素は、端の補間のためだけのもの)。
        /// 複数の Sprite (サブアセット) があれば、サブアセットの範囲で分けて渡す (part = そのサブアセットだけ、-1 = 全部)。
        /// </remarks>
        static void ForEachQuad(SvcSetData d, Action<float, float, float, float, int> f, int part = -1)
        {
            var cells = new List<Rect>();
            if (d.HasParts)
                for (int i = 0; i < d.parts.Length; i++)
                    if (part < 0 || part == i) cells.Add(SubAssets.WorkRect(d, i));
            if (!d.HasParts)
            {
                var ir = d.report.indexRect;
                cells.Add(d.report.sourceWidth > 0 && d.report.sourceHeight > 0
                    ? new Rect(-ir.x, -ir.y, d.report.sourceWidth, d.report.sourceHeight) : new Rect(0, 0, ir.width, ir.height));
            }

            var rects = d.QuadRects;
            const int S = SpriteVariantBuilder.DiceLayout.Stride;
            int n = rects.Length / S;
            for (int i = 0; i < n; i++)
            {
                var v = d.VisibleRect(i);
                float x0 = v.xMin, y0 = v.yMin, x1 = v.xMax, y1 = v.yMax;
                if (x1 <= x0 || y1 <= y0) continue;
                foreach (var c in cells)
                {
                    float cx0 = Mathf.Max(x0, c.xMin), cy0 = Mathf.Max(y0, c.yMin), cx1 = Mathf.Min(x1, c.xMax), cy1 = Mathf.Min(y1, c.yMax);
                    if (cx1 - cx0 > 0.01f && cy1 - cy0 > 0.01f) f(cx0, cy0, cx1, cy1, i);
                }
            }
        }

        /// <summary>Sprite を作る。part = サブアセットの番号 (サブアセットが無ければ -1)。</summary>
        public static Sprite Create(Texture2D atlas, SvcSetData d, string name, int part = -1)
        {
            var ir = d.report.indexRect;
            float ww = ir.width, wh = ir.height;
            // サブアセット: 範囲・ピボット・Pixels Per Unit はその Sprite のもの
            var pt = part >= 0 ? d.parts[part] : null;
            var origin = Vector2.zero;
            var pivot = d.pivot;
            float ppu = Mathf.Max(1e-3f, d.pixelsPerUnit);
            if (pt != null)
            {
                var wr = SubAssets.WorkRect(d, part);
                (ww, wh, origin, pivot) = (wr.width, wr.height, wr.position, pt.pivot);
                ppu = Mathf.Max(1e-3f, pt.ppu * wr.width / Mathf.Max(1, pt.w));
            }

            int aw = atlas.width, ah = atlas.height;
            float scale = Mathf.Min(aw / ww, ah / wh);
            // 浮動小数の丸めでテクスチャからわずかにはみ出すと Sprite.Create が失敗するので、テクスチャの大きさに収める
            // (例: 幅 564 を 432 に縮めると 564 × (432 / 564) = 432.00003)
            var rect = new Rect(0, 0, Mathf.Min(aw, ww * scale), Mathf.Min(ah, wh * scale));
            var border = d.spriteBorder != null && d.spriteBorder.Length == 4
                ? new Vector4(d.spriteBorder[0], d.spriteBorder[1], d.spriteBorder[2], d.spriteBorder[3]) * scale : Vector4.zero;
            var sprite = Sprite.Create(atlas, rect, pivot, ppu * scale, 0, SpriteMeshType.FullRect, border, false);
            sprite.name = name;

            float px = origin.x + pivot.x * ww, py = origin.y + pivot.y * wh;
            bool bones = d.HasBones;
            var g = Geometry(d, bones, part);
            // 縮小したとき、縦の倍率は横とわずかに違う (画素数を整数に丸めるため)。元画像と同じ高さになるように合わせる (ボーンがあるときは骨の位置とそろえて何もしない)
            float ppuY = !bones && d.heightScale > 0 ? ppu * d.heightScale : ppu;
            var pos = g.pos.Select(p => new Vector3((p.x - px) / ppu, (p.y - py) / ppuY, 0)).ToList();
            // 色違いごとのブロック: 描く色違いのビットを UV の整数部に入れる (u に 0〜9 番、v に 10〜19 番。シェーダーが読んで描かない色違いでは消す)
            var uv = g.atlas.Select((p, i) =>
            {
                int m = i < g.masks.Count ? g.masks[i] : 0, vm = m & ~SpriteVariantBuilder.DiceLayout.BilinearBit & ~SvcSetData.OwnBit;
                float u = p.x / aw + 2 * (vm & 1023);
                // FSR 1 のセットで、バイリニアで描く四角形は u を負にする (頂点のデータは増えない。シェーダーが −1 − u で戻す)
                return new Vector2(m != vm ? -1 - u : u, p.y / ah + 2 * (vm >> 10));
            }).ToList();
            // カラーシフト: カラーシフト区画を読む位置 (絵の中の位置、0〜1)。専用のブロックは負 (地図を当てない)
            var mapUv = d.IsShared ? g.pos.Select((p, i) => i < g.masks.Count && (g.masks[i] & SvcSetData.OwnBit) != 0
                ? new Vector2(-1, -1) : new Vector2(p.x / ww, p.y / wh)).ToArray() : null;
            var idx = g.idx.Select(i => (ushort)i).ToList();
            var weights = g.weights;

            if (pos.Count == 0)
            {
                // 描くものが無い。退化した三角形を 1 つ置く
                pos.Add(Vector3.zero);
                uv.Add(Vector2.zero);
                idx.AddRange(new ushort[] { 0, 0, 0 });
                weights = null;
            }

            sprite.SetVertexCount(pos.Count);
            using (var p = new NativeArray<Vector3>(pos.ToArray(), Allocator.Temp))
                sprite.SetVertexAttribute(VertexAttribute.Position, p);
            using (var t = new NativeArray<Vector2>(uv.ToArray(), Allocator.Temp))
                sprite.SetVertexAttribute(VertexAttribute.TexCoord0, t);
            if (mapUv != null && mapUv.Length == pos.Count)
                using (var t = new NativeArray<Vector2>(mapUv, Allocator.Temp))
                    sprite.SetVertexAttribute(VertexAttribute.TexCoord1, t);
            using (var ix = new NativeArray<ushort>(idx.ToArray(), Allocator.Temp))
                sprite.SetIndices(ix);

            // ボーン (Skinning Editor から取り込んだもの)。SpriteSkin (2D Animation) で動かせる
            if (bones && weights != null && weights.Count == pos.Count && CustomMesh.RuntimeBones(d, out var sb, out var bp))
            {
                // Sprite の単位は ppu * scale ではなく ppu で作っているので、そのまま使える
                sprite.SetBones(sb);
                using (var b = new NativeArray<Matrix4x4>(bp, Allocator.Temp))
                    sprite.SetBindPoses(b);
                using (var w = new NativeArray<BoneWeight>(weights.ToArray(), Allocator.Temp))
                    sprite.SetVertexAttribute(VertexAttribute.BlendWeight, w);
            }

            // Physics Shape (切り取った範囲の画素座標、左下が原点)。Sprite の範囲の外の点は端に寄せる
            {
                var shapes = new List<Vector2[]>();
                // サブアセットのものは元画像の画素座標なので、縮小した分を合わせる
                var polys = pt == null ? SpriteVariantBuilder.GetPhysicsShape(d)
                    : SpriteVariantBuilder.ReadShape(pt.shape, pt.shapeCounts).Select(q => q.Select(v => new Vector2(v.x * ww / pt.w, v.y * wh / pt.h)).ToArray()).ToList();
                foreach (var poly in polys)
                {
                    if (poly.Length < 3) continue;
                    shapes.Add(poly.Select(v => new Vector2(Mathf.Clamp(v.x, 0, ww) * scale, Mathf.Clamp(v.y, 0, wh) * scale)).ToArray());
                }

                if (shapes.Count > 0) sprite.OverridePhysicsShape(shapes);
            }

            return sprite;
        }
    }
}
