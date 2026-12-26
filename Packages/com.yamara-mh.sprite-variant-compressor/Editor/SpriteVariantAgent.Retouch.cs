using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 元画像の手直し (SVCRetouch): エージェントが絵を見て、汚れを消す・ジャギーを整えるなどを、どこにどの道具を使うか決めて指定する。
    /// 流れ: RetouchSheets (拡大した絵を見る) → PreviewRetouch (前後を見比べる) → SetRetouchAndBuild。
    /// </summary>
    public static partial class SpriteVariantAgent
    {
        [Serializable]
        internal sealed class RetouchList
        {
            public List<SVCRetouch> items;
        }

        [Serializable]
        sealed class RetouchPreview
        {
            public string[] files;
            public string[] errors;
        }

        /// <summary>
        /// 元画像 (今の手直しを当てたもの) を tile 画素四方に分け、zoom 倍に拡大した PNG を outDir に書く。rendered なら、右に同じ範囲の
        /// 描画結果 (今の .svcset を 2 倍で描いたもの) を並べる。縁の目盛りは画像座標 (5 画素ごと。数字は 20 画素ごと)、grid なら 10 画素ごとの線も引く。
        /// w・h が 0 なら画像の全体。戻り値は書いたファイルの JSON (名前に範囲の左上の座標が入る)。何も描かれていない区画は書かない。
        /// </summary>
        public static string RetouchSheets(string svcsetPath, string outDir, int x = 0, int y = 0, int w = 0, int h = 0, int tile = 128, int zoom = 6, int variant = 0, bool rendered = true, bool grid = false)
        {
            var d = SvcSetFile.Read(svcsetPath);
            var src = ReadSource(d.sourcePaths[variant], out int sw, out int sh) ?? throw new InvalidOperationException("Cannot read " + d.sourcePaths[variant]);
            src = Retouch.Apply(src, sw, sh, d.settings?.retouch, variant);
            Color32[] ren = null;
            int rw = 0, rh = 0;
            if (rendered) ren = SVCRender.RenderVariant(d, variant, 2, out rw, out rh);
            if (ren != null && (rw != sw * 2 || rh != sh * 2)) ren = null;
            Directory.CreateDirectory(outDir);
            var files = new List<string>();
            if (w <= 0) w = sw - x;
            if (h <= 0) h = sh - y;
            tile = Math.Max(8, tile);
            zoom = Math.Max(1, zoom);
            for (int ty = y; ty < Math.Min(sh, y + h); ty += tile)
                for (int tx = x; tx < Math.Min(sw, x + w); tx += tile)
                {
                    int tw = Math.Min(tile, Math.Min(sw, x + w) - tx), th = Math.Min(tile, Math.Min(sh, y + h) - ty);
                    bool any = false;
                    for (int yy = ty; yy < ty + th && !any; yy++)
                        for (int xx = tx; xx < tx + tw && !any; xx++) any = src[(sh - 1 - yy) * sw + xx].a > 0;
                    if (!any) continue;
                    int cw = tw * zoom + Sheet.Left, ch = th * zoom + Sheet.Top;
                    var s = new Sheet(ren != null ? cw * 2 : cw, ch);
                    s.Crop(src, sw, sh, 1, tx, ty, tw, th, zoom, 0, 0, grid);
                    if (ren != null) s.Crop(ren, rw, rh, 2, tx, ty, tw, th, zoom, cw, 0, grid);
                    files.Add(s.Write(Path.Combine(outDir, $"x{tx:0000}_y{ty:0000}.png")));
                }

            return JsonUtility.ToJson(new FileList { files = files.Select(f => f.Replace('\\', '/')).ToArray() }, true);
        }

        /// <summary>
        /// 手直し (SVCRetouch を {"items":[...]} で包んだ JSON) を当てる前 (左) と後 (右) の拡大を、項目ごとに並べた PNG を書く。ビルドはしない。
        /// clear = false なら、今の手直しを当てた絵を「前」にする。後の絵にはすべての項目を当てる。左上の番号は items の添え字。
        /// </summary>
        public static string PreviewRetouch(string svcsetPath, string retouchJson, string outDir, int zoom = 8, bool clear = false, int variant = 0)
        {
            var d = SvcSetFile.ReadHeaderOnly(svcsetPath);
            var src = ReadSource(d.sourcePaths[variant], out int sw, out int sh) ?? throw new InvalidOperationException("Cannot read " + d.sourcePaths[variant]);
            var items = ParseRetouch(retouchJson, sw, sh, out var errors);
            var before = clear ? src : Retouch.Apply(src, sw, sh, d.settings?.retouch, variant);
            var after = Retouch.Apply(before, sw, sh, items, variant);
            var files = PreviewSheets(before, after, sw, sh, items, outDir, zoom);
            return JsonUtility.ToJson(new RetouchPreview { files = files.Select(f => f.Replace('\\', '/')).ToArray(), errors = errors.ToArray() }, true);
        }

        /// <summary>手直しの前 (左) と後 (右) の拡大を、項目ごとに並べた PNG を書く。</summary>
        internal static List<string> PreviewSheets(Color32[] before, Color32[] after, int sw, int sh, List<SVCRetouch> items, string outDir, int zoom)
        {
            const int Margin = 12, PerSheet = 8, Max = 64;
            Directory.CreateDirectory(outDir);
            var files = new List<string>();
            var boxes = items.Select(r =>
            {
                bool line = r.tool == "line";
                float x0 = line ? Math.Min(r.x, r.x2) : r.x, y0 = line ? Math.Min(r.y, r.y2) : r.y, x1 = line ? Math.Max(r.x, r.x2) + 1 : r.x + r.w, y1 = line ? Math.Max(r.y, r.y2) + 1 : r.y + r.h;
                // 大きな範囲は真ん中だけ
                int cx = (int)(x0 + x1) / 2, cy = (int)(y0 + y1) / 2, hw = Math.Min(Max, (int)(x1 - x0) + 2 * Margin) / 2, hh = Math.Min(Max, (int)(y1 - y0) + 2 * Margin) / 2;
                int bx = Math.Max(0, cx - hw), by = Math.Max(0, cy - hh);
                return new RectInt(bx, by, Math.Min(sw, cx + hw) - bx, Math.Min(sh, cy + hh) - by);
            }).ToArray();
            for (int i0 = 0; i0 < boxes.Length; i0 += PerSheet)
            {
                // 2 列に、上から詰める
                var part = boxes.Skip(i0).Take(PerSheet).ToArray();
                int colW = part.Max(b => 2 * (b.width * zoom + Sheet.Left)) + 8;
                var at = new Vector2Int[part.Length];
                var bottom = new int[2];
                for (int i = 0; i < part.Length; i++)
                {
                    int c = bottom[0] <= bottom[1] ? 0 : 1;
                    at[i] = new Vector2Int(c * colW, bottom[c]);
                    bottom[c] += part[i].height * zoom + Sheet.Top + 8;
                }

                var s = new Sheet(part.Length > 1 ? colW * 2 : colW, bottom.Max());
                for (int i = 0; i < part.Length; i++)
                {
                    var b = part[i];
                    s.Crop(before, sw, sh, 1, b.x, b.y, b.width, b.height, zoom, at[i].x, at[i].y, false);
                    s.Crop(after, sw, sh, 1, b.x, b.y, b.width, b.height, zoom, at[i].x + b.width * zoom + Sheet.Left, at[i].y, false);
                    s.Number(i0 + i, at[i].x + 1, at[i].y + 1, new Color32(220, 0, 0, 255));
                }

                files.Add(s.Write(Path.Combine(outDir, $"preview_{i0 / PerSheet:00}.png")));
            }

            return files;
        }

        /// <summary>AI に見せる、元画像 (左) と試しに作った描画結果 (右。2 倍で描いたもの) を並べた拡大図。160 画素四方の 4 倍 (大きな絵は、64 枚に収まるように広げる)。</summary>
        internal static List<string> CompareSheets(Color32[] src, Color32[] ren, int sw, int sh, string outDir)
        {
            var files = new List<string>();
            int tile = 160;
            while (((sw + tile - 1) / tile) * ((sh + tile - 1) / tile) > 64) tile += 16;
            int zoom = Mathf.Clamp(640 / tile, 2, 4);
            for (int y = 0; y < sh; y += tile)
                for (int x = 0; x < sw; x += tile)
                {
                    int w = Math.Min(tile, sw - x), h = Math.Min(tile, sh - y);
                    bool any = false;
                    for (int j = y; j < y + h && !any; j++)
                        for (int i = x; i < x + w && !any; i++) any = src[(sh - 1 - j) * sw + i].a > 0;
                    if (!any) continue;
                    int cw = w * zoom + Sheet.Left;
                    var s = new Sheet(cw * 2, h * zoom + Sheet.Top);
                    s.Crop(src, sw, sh, 1, x, y, w, h, zoom, 0, 0, false);
                    s.Crop(ren, sw * 2, sh * 2, 2, x, y, w, h, zoom, cw, 0, false);
                    files.Add(s.Write(Path.Combine(outDir, $"compare_x{x:0000}_y{y:0000}.png")));
                }

            return files;
        }

        /// <summary>AI に見せる絵: 色違いごとの全体図と、1 番目の色違いの、全体を分けた拡大図 (多くて 64 枚。縦長の背景なら 128 画素四方の 6 倍。粗いと、1〜3 画素の傷をほとんど見落とす。何も描かれていない区画は書かない)。</summary>
        internal static List<string> AiSheets(IList<Color32[]> src, int sw, int sh, string outDir)
        {
            Directory.CreateDirectory(outDir);
            var files = new List<string>();
            int big = Math.Max(1, 1400 / Math.Max(sw, sh));
            for (int k = 0; k < src.Count; k++)
            {
                var o = new Sheet(sw * big + Sheet.Left, sh * big + Sheet.Top);
                o.Crop(src[k], sw, sh, 1, 0, 0, sw, sh, big, 0, 0, false);
                files.Add(o.Write(Path.Combine(outDir, $"overview_{k}.png")));
            }

            int tile = 128;
            while (((sw + tile - 1) / tile) * ((sh + tile - 1) / tile) > 64) tile += 16;
            int zoom = Mathf.Clamp(768 / tile, 2, 6);
            for (int y = 0; y < sh; y += tile)
                for (int x = 0; x < sw; x += tile)
                {
                    int w = Math.Min(tile, sw - x), h = Math.Min(tile, sh - y);
                    bool any = false;
                    for (int j = y; j < y + h && !any; j++)
                        for (int i = x; i < x + w && !any; i++) any = src[0][(sh - 1 - j) * sw + i].a > 0;
                    if (!any) continue;
                    var s = new Sheet(w * zoom + Sheet.Left, h * zoom + Sheet.Top);
                    s.Crop(src[0], sw, sh, 1, x, y, w, h, zoom, 0, 0, false);
                    files.Add(s.Write(Path.Combine(outDir, $"x{x:0000}_y{y:0000}.png")));
                }

            return files;
        }

        /// <summary>
        /// 手直しを足して作り直す (元画像のファイルは変えない)。clear = true なら、今の手直しを消してから足す。outputPath を渡すと、
        /// 元の .svcset はそのままで、そこに作る。間違った指定があれば、作らずに例外にする。戻り値は Describe (ブロックなし)。
        /// </summary>
        public static string SetRetouchAndBuild(string svcsetPath, string retouchJson, bool clear = false, string outputPath = null)
        {
            var d = SvcSetFile.ReadHeaderOnly(svcsetPath);
            var s = (d.settings ?? new SpriteVariantBuildSettings()).Clone();
            if (ReadSource(d.sourcePaths[0], out int sw, out int sh) == null) throw new InvalidOperationException("Cannot read " + d.sourcePaths[0]);
            var items = ParseRetouch(retouchJson, sw, sh, out var errors);
            if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors));
            if (clear) s.retouch.Clear();
            s.retouch.AddRange(items);
            string to = string.IsNullOrEmpty(outputPath) ? svcsetPath : outputPath;
            BuildWith(to, d, s);
            return Describe(to, false);
        }

        /// <summary>今の手直しの一覧 (JSON。{"items":[...]})。</summary>
        public static string GetRetouch(string svcsetPath) =>
            JsonUtility.ToJson(new RetouchList { items = SvcSetFile.ReadHeaderOnly(svcsetPath).settings?.retouch ?? new List<SVCRetouch>() }, true);

        internal static List<SVCRetouch> ParseRetouch(string json, int w, int h, out List<string> errors)
        {
            var items = string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<RetouchList>(json)?.items;
            items ??= new List<SVCRetouch>();
            errors = new List<string>();
            for (int i = 0; i < items.Count; i++)
                if (Retouch.Check(items[i], w, h) is string e) errors.Add($"items[{i}]: {e}");
            return items;
        }

        /// <summary>目盛りの付いた拡大図を並べる紙 (上が原点)。</summary>
        sealed class Sheet
        {
            internal const int Left = 22, Top = 12;
            readonly int _w, _h;
            readonly Color32[] _px;

            internal Sheet(int w, int h)
            {
                (_w, _h) = (w, h);
                _px = new Color32[w * h];
                for (int i = 0; i < _px.Length; i++) _px[i] = new Color32(255, 255, 255, 255);
            }

            void Put(int x, int y, Color32 c)
            {
                if (x >= 0 && y >= 0 && x < _w && y < _h) _px[(_h - 1 - y) * _w + x] = c;
            }

            /// <summary>src (左下から。1 画素 = 1 / res 画像座標) の範囲を (px, py) に描く。</summary>
            internal void Crop(Color32[] src, int sw, int sh, int res, int x, int y, int w, int h, int zoom, int px, int py, bool grid)
            {
                var ink = new Color32(60, 60, 60, 255);
                int ox = px + Left, oy = py + Top;
                for (int j = 0; j < h * zoom; j++)
                    for (int i = 0; i < w * zoom; i++)
                    {
                        int sx = x * res + i * res / zoom, sy = y * res + j * res / zoom;
                        var c = src[(sh - 1 - sy) * sw + sx];
                        // 透明な所は市松模様
                        int bg = ((i >> 3) + (j >> 3) & 1) == 0 ? 200 : 230, a = c.a;
                        byte Mix(int v) => (byte)((v * a + bg * (255 - a)) / 255);
                        c = new Color32(Mix(c.r), Mix(c.g), Mix(c.b), 255);
                        if (grid && ((x + i / zoom) % 10 == 0 && i % zoom == 0 || (y + j / zoom) % 10 == 0 && j % zoom == 0)) c = Color32.Lerp(c, new Color32(255, 0, 255, 255), 0.35f);
                        Put(ox + i, oy + j, c);
                    }

                for (int i = 0; i < w; i++)
                {
                    if ((x + i) % 5 != 0) continue;
                    for (int t = 0; t < ((x + i) % 10 == 0 ? 4 : 2); t++) Put(ox + i * zoom, oy - 1 - t, ink);
                    if ((x + i) % 20 == 0) Number(x + i, ox + i * zoom + 2, py + 1, ink);
                }

                for (int j = 0; j < h; j++)
                {
                    if ((y + j) % 5 != 0) continue;
                    for (int t = 0; t < ((y + j) % 10 == 0 ? 4 : 2); t++) Put(ox - 1 - t, oy + j * zoom, ink);
                    if ((y + j) % 20 == 0) Number(y + j, px, oy + j * zoom + 1, ink);
                }
            }

            // 3 × 5 の数字 (上の行から 3 ビットずつ)
            static readonly int[] Digits = { 0x7B6F, 0x2C97, 0x73E7, 0x73CF, 0x5BC9, 0x79CF, 0x79EF, 0x7249, 0x7BEF, 0x7BCF };

            internal void Number(int v, int x, int y, Color32 c)
            {
                foreach (char ch in v.ToString())
                {
                    int g = Digits[ch - '0'];
                    for (int i = 0; i < 15; i++)
                        if ((g >> (14 - i) & 1) != 0) Put(x + i % 3, y + i / 3, c);
                    x += 4;
                }
            }

            internal string Write(string path) => WritePng(path, _px, _w, _h);
        }
    }
}
