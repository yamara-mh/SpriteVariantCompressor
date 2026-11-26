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

        /// <summary>四角形が覆う画素数 (作業用の画像の画素)。mirrorClip なら線対称の反転側で描く範囲だけ。</summary>
        public static long CoveredPixels(SvcSetData d, bool mirrorClip)
        {
            long sum = 0;
            ForEachQuad(d, mirrorClip, (x0, y0, x1, y1, r) => sum += (long)(x1 - x0) * (y1 - y0));
            return sum;
        }

        /// <summary>四角形の数。</summary>
        public static int QuadCount(SvcSetData d, bool mirrorClip)
        {
            int n = 0;
            ForEachQuad(d, mirrorClip, (x0, y0, x1, y1, r) => n++);
            return n;
        }

        /// <summary>描く四角形ごとに (x0, y0, x1, y1, 区間の番号) を渡す (切り取った範囲の画素座標)。</summary>
        static void ForEachQuad(SvcSetData d, bool mirrorClip, Action<int, int, int, int, int> f)
        {
            var ir = d.report.indexRect;
            // 反転側で描く範囲 (切り取った範囲の画素座標)
            int clipLo = int.MinValue, clipHi = int.MaxValue;
            bool vert = d.mirrorAxis == 1;
            if (mirrorClip)
            {
                int origin = vert ? ir.x : ir.y;
                clipLo = d.mirrorMin - origin;
                clipHi = d.mirrorMax - origin + 1; // 終わりは含まない
            }

            var rects = d.QuadRects;
            const int S = SpriteVariantBuilder.DiceLayout.Stride;
            int n = rects.Length / S;
            for (int i = 0; i < n; i++)
            {
                int rx = rects[i * S], ry = rects[i * S + 1];
                int x0 = rx, y0 = ry, x1 = rx + rects[i * S + 2], y1 = ry + rects[i * S + 3];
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
            var pos = new List<Vector3>();
            var uv = new List<Vector2>();
            var idx = new List<ushort>();
            var rects = d.QuadRects;
            ForEachQuad(d, mirrorClip, (x0, y0, x1, y1, ri) =>
            {
                if (pos.Count + 4 > ushort.MaxValue) return;
                ushort v0 = (ushort)pos.Count;
                foreach (var (x, y) in new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) })
                {
                    pos.Add(new Vector3((x - px) / ppu, (y - py) / ppu, 0));
                    // 使い回すブロックは、元のブロックを反転・回転した向きで指す
                    var a = SpriteVariantBuilder.DiceLayout.AtlasPoint(rects, ri, x, y);
                    uv.Add(new Vector2(a.x / aw, a.y / ah));
                }

                idx.Add(v0);
                idx.Add((ushort)(v0 + 2));
                idx.Add((ushort)(v0 + 1));
                idx.Add(v0);
                idx.Add((ushort)(v0 + 3));
                idx.Add((ushort)(v0 + 2));
            });

            if (pos.Count == 0)
            {
                // 描くものが無い (反転側がすべて範囲外)。退化した三角形を 1 つ置く
                pos.Add(Vector3.zero);
                uv.Add(Vector2.zero);
                idx.AddRange(new ushort[] { 0, 0, 0 });
            }

            sprite.SetVertexCount(pos.Count);
            using (var p = new NativeArray<Vector3>(pos.ToArray(), Allocator.Temp))
                sprite.SetVertexAttribute(VertexAttribute.Position, p);
            using (var t = new NativeArray<Vector2>(uv.ToArray(), Allocator.Temp))
                sprite.SetVertexAttribute(VertexAttribute.TexCoord0, t);
            using (var ix = new NativeArray<ushort>(idx.ToArray(), Allocator.Temp))
                sprite.SetIndices(ix);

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
