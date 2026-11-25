using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.U2D;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// ダイシングしたインデックス (アトラス) を、元の大きさのまま描く Sprite を作る。
    /// 区間 (帯ごとの不透明な範囲) ごとに四角形を置き、UV でアトラスの中の区間を指す。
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

        /// <param name="mirrorClip">true なら線対称の反転側用 (反転側で描く範囲だけ)。</param>
        public static Sprite Create(Texture2D atlas, SvcSetData d, bool mirrorClip, string name)
        {
            var ir = d.report.indexRect;
            int ww = ir.width, wh = ir.height;
            int aw = atlas.width, ah = atlas.height;
            float scale = Mathf.Min(aw / (float)ww, ah / (float)wh);
            float ppu = Mathf.Max(1e-3f, d.pixelsPerUnit);
            var rect = new Rect(0, 0, ww * scale, wh * scale);
            var sprite = Sprite.Create(atlas, rect, d.pivot, ppu * scale, 0, SpriteMeshType.FullRect, Vector4.zero, false);
            sprite.name = name;

            // 反転側で描く範囲 (切り取った範囲の画素座標)
            int clipLo = int.MinValue, clipHi = int.MaxValue;
            bool vert = d.mirrorAxis == 1;
            if (mirrorClip)
            {
                int origin = vert ? ir.x : ir.y;
                clipLo = d.mirrorMin - origin;
                clipHi = d.mirrorMax - origin + 1; // 終わりは含まない
            }

            int n = d.diceRects.Length / 6;
            float px = d.pivot.x * ww, py = d.pivot.y * wh;
            var pos = new List<Vector3>(n * 4);
            var uv = new List<Vector2>(n * 4);
            var idx = new List<ushort>(n * 6);
            for (int i = 0; i < n; i++)
            {
                int rx = d.diceRects[i * 6], ry = d.diceRects[i * 6 + 1];
                int x0 = rx, y0 = ry, x1 = rx + d.diceRects[i * 6 + 2], y1 = ry + d.diceRects[i * 6 + 3];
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
                // アトラスでの位置 = 区間の中の位置 + (ax, ay)
                int ax = d.diceRects[i * 6 + 4] - rx, ay = d.diceRects[i * 6 + 5] - ry;
                if (pos.Count + 4 > ushort.MaxValue) break;
                ushort v0 = (ushort)pos.Count;
                foreach (var (x, y) in new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) })
                {
                    pos.Add(new Vector3((x - px) / ppu, (y - py) / ppu, 0));
                    uv.Add(new Vector2((x + ax) / (float)aw, (y + ay) / (float)ah));
                }

                idx.Add(v0);
                idx.Add((ushort)(v0 + 2));
                idx.Add((ushort)(v0 + 1));
                idx.Add(v0);
                idx.Add((ushort)(v0 + 3));
                idx.Add((ushort)(v0 + 2));
            }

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

            // Physics Shape (元画像のアルファから作った輪郭。輪郭の座標は範囲の中心が原点、OverridePhysicsShape は左下が原点)
            if (!mirrorClip && d.diceOutline != null && d.diceOutlineCounts != null)
            {
                var shapes = new List<Vector2[]>();
                int o = 0;
                foreach (int c in d.diceOutlineCounts)
                {
                    var pts = new Vector2[c];
                    for (int j = 0; j < c; j++, o++)
                        pts[j] = new Vector2((d.diceOutline[o * 2] + ww * 0.5f) * scale, (d.diceOutline[o * 2 + 1] + wh * 0.5f) * scale);
                    if (c >= 3) shapes.Add(pts);
                }

                if (shapes.Count > 0) sprite.OverridePhysicsShape(shapes);
            }

            return sprite;
        }
    }
}
