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
        /// <summary>線対称で、反転側に描かない範囲 (反転すると画像の外にはみ出す部分) があるか。</summary>
        public static bool NeedsMirrorClip(SvcSetData d)
        {
            var ir = d.report.indexRect;
            int lo = d.mirrorAxis == 1 ? ir.xMin : ir.yMin, hi = (d.mirrorAxis == 1 ? ir.xMax : ir.yMax) - 1;
            return d.mirrorMin > lo || d.mirrorMax < hi;
        }

        /// <summary>メッシュが覆う画素数 (作業用の画像の画素)。mirrorClip なら線対称の反転側で描く範囲だけ。</summary>
        public static long CoveredPixels(SvcSetData d, bool mirrorClip)
        {
            if (!d.HasCustomMesh)
            {
                double sum = 0;
                // 色違いごとのブロックは、色違い 0 で描くものだけ数える
                ForEachQuad(d, mirrorClip, (x0, y0, x1, y1, r) =>
                {
                    if (SpriteVariantBuilder.DiceLayout.InMask(d.diceMasks != null && r < d.diceMasks.Length ? d.diceMasks[r] : 0, 0))
                        sum += (double)(x1 - x0) * (y1 - y0);
                });
                return (long)Math.Round(sum);
            }

            var g = Geometry(d, mirrorClip, false);
            double area = 0;
            for (int i = 0; i + 2 < g.idx.Count; i += 3)
            {
                if (!SpriteVariantBuilder.DiceLayout.InMask(g.masks.Count > g.idx[i] ? g.masks[g.idx[i]] : 0, 0)) continue;
                Vector2 a = g.pos[g.idx[i]], b = g.pos[g.idx[i + 1]], c = g.pos[g.idx[i + 2]];
                area += Math.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * 0.5;
            }

            return (long)area;
        }

        /// <summary>頂点の数。</summary>
        public static int VertexCount(SvcSetData d, bool mirrorClip) => d.HasCustomMesh ? Geometry(d, mirrorClip, false).pos.Count : QuadCount(d, mirrorClip) * 4;

        /// <summary>
        /// 描くメッシュ (作業用の画像の画素座標・アトラスの画素座標・三角形・ウェイト)。
        /// 取り込んだメッシュ (Custom Outline / Skinning) があれば、それをブロックの四角形で切ったもの、無ければブロックの四角形。
        /// </summary>
        public static (List<Vector2> pos, List<Vector2> atlas, List<int> idx, List<BoneWeight> weights, List<int> masks) Geometry(SvcSetData d, bool mirrorClip, bool withWeights)
        {
            var quads = new List<(float x0, float y0, float x1, float y1, int r)>();
            ForEachQuad(d, mirrorClip, (x0, y0, x1, y1, r) => quads.Add((x0, y0, x1, y1, r)));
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
                    // 使い回すブロックは、元のブロックを反転・回転した向きで指す
                    atlas.Add(SpriteVariantBuilder.DiceLayout.AtlasPoint(rects, q.r, x, y));
                    masks.Add(d.diceMasks != null && q.r < d.diceMasks.Length ? d.diceMasks[q.r] : 0);
                }

                idx.AddRange(new[] { v0, v0 + 2, v0 + 1, v0, v0 + 3, v0 + 2 });
            }

            return (pos, atlas, idx, null, masks);
        }

        /// <summary>四角形の数。</summary>
        public static int QuadCount(SvcSetData d, bool mirrorClip)
        {
            int n = 0;
            ForEachQuad(d, mirrorClip, (x0, y0, x1, y1, r) => n++);
            return n;
        }

        /// <summary>
        /// 描く四角形ごとに (x0, y0, x1, y1, 区間の番号) を渡す (切り取った範囲の画素座標)。
        /// 線対称では、どちらの側も対称線で切る (対称線が画素の中央を通るとき、真ん中の列・行は両側で半分ずつ描く)。
        /// </summary>
        static void ForEachQuad(SvcSetData d, bool mirrorClip, Action<float, float, float, float, int> f)
        {
            var ir = d.report.indexRect;
            float clipLo = float.MinValue, clipHi = float.MaxValue;
            bool vert = d.mirrorAxis == 1;
            if (d.IsMirrored)
            {
                int origin = vert ? ir.x : ir.y;
                float line = (d.mirrorSum + 1) * 0.5f - origin;
                int size = vert ? ir.width : ir.height;
                // 対称線は残した側の端 (広い側が低い側なら上端・右端)
                if (line >= size * 0.5f) clipHi = line;
                else clipLo = line;
                if (mirrorClip)
                {
                    // 反転側で描く範囲 (切り取った範囲の画素座標)
                    clipLo = Math.Max(clipLo, d.mirrorMin - origin);
                    clipHi = Math.Min(clipHi, d.mirrorMax - origin + 1); // 終わりは含まない
                }
            }

            var rects = d.QuadRects;
            const int S = SpriteVariantBuilder.DiceLayout.Stride;
            int n = rects.Length / S;
            for (int i = 0; i < n; i++)
            {
                int rx = rects[i * S], ry = rects[i * S + 1];
                float x0 = rx, y0 = ry, x1 = rx + rects[i * S + 2], y1 = ry + rects[i * S + 3];
                if (vert)
                {
                    x0 = Math.Max(x0, clipLo);
                    x1 = Math.Min(x1, clipHi);
                }
                else
                {
                    y0 = Math.Max(y0, clipLo);
                    y1 = Math.Min(y1, clipHi);
                }

                if (x1 <= x0 || y1 <= y0) continue;
                f(x0, y0, x1, y1, i);
            }
        }

        /// <param name="mirrorClip">true なら線対称の反転側用 (反転側で描く範囲だけ)。</param>
        public static Sprite Create(Texture2D atlas, SvcSetData d, bool mirrorClip, string name)
        {
            var ir = d.report.indexRect;
            int ww = ir.width, wh = ir.height;
            int aw = atlas.width, ah = atlas.height;
            float scale = Mathf.Min(aw / (float)ww, ah / (float)wh);
            float ppu = Mathf.Max(1e-3f, d.pixelsPerUnit);
            var rect = new Rect(0, 0, ww * scale, wh * scale);
            var border = d.spriteBorder != null && d.spriteBorder.Length == 4 && !mirrorClip
                ? new Vector4(d.spriteBorder[0], d.spriteBorder[1], d.spriteBorder[2], d.spriteBorder[3]) * scale : Vector4.zero;
            var sprite = Sprite.Create(atlas, rect, d.pivot, ppu * scale, 0, SpriteMeshType.FullRect, border, false);
            sprite.name = name;

            float px = d.pivot.x * ww, py = d.pivot.y * wh;
            bool bones = !mirrorClip && d.HasBones;
            var g = Geometry(d, mirrorClip, bones);
            var pos = g.pos.Select(p => new Vector3((p.x - px) / ppu, (p.y - py) / ppu, 0)).ToList();
            // 色違いごとのブロック: 描く色違いのビットを UV の整数部に入れる (u に 0〜9 番、v に 10〜19 番。シェーダーが読んで描かない色違いでは消す)
            var uv = g.atlas.Select((p, i) =>
            {
                int m = i < g.masks.Count ? g.masks[i] : 0;
                return new Vector2(p.x / aw + 2 * (m & 1023), p.y / ah + 2 * (m >> 10));
            }).ToList();
            var idx = g.idx.Select(i => (ushort)i).ToList();
            var weights = g.weights;

            if (pos.Count == 0)
            {
                // 描くものが無い (反転側がすべて範囲外)。退化した三角形を 1 つ置く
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
            // (線対称では対称線の向こう側が切られ、片側の形になる)
            if (!mirrorClip)
            {
                var shapes = new List<Vector2[]>();
                foreach (var poly in SpriteVariantBuilder.GetPhysicsShape(d))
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
