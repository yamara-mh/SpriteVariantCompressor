using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>.svcset の中身を、シェーダーと同じ計算で CPU で描く (インスペクタの表示・拡大を選ぶ 1 回目の描き戻し・エージェント用)。</summary>
    internal static class SVCRender
    {
        /// <summary>描くために展開した中身。色違いごと・倍率ごとに展開し直さないように、セットごとに覚えておく (中身が入れ替わったら作り直す)。</summary>
        internal sealed class Decoded
        {
            public object[] of;
            public Color32[] index, palette;
            public SpriteVariantBuilder.DiceLayout dice;
            public int iw, ih;
        }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SvcSetData, Decoded> DecodedSets = new System.Runtime.CompilerServices.ConditionalWeakTable<SvcSetData, Decoded>();

        internal static Decoded DecodedOf(SvcSetData data)
        {
            var of = new object[]
            {
                data.indexAstc, data.indexAstcBase64, data.indexPng, data.indexPngBase64, data.palettePng, data.palettePngBase64, data.diceRects, data.diceMasks, data.diceClips, data.diceBilinear,
                data.settings, (data.indexWidth, data.indexHeight, data.indexBlock, data.plain, data.settings?.indexBlock, data.report.indexRect),
            };
            if (DecodedSets.TryGetValue(data, out var hit) && Same(hit.of, of)) return hit;
            byte[] FromB64(string b) => string.IsNullOrEmpty(b) ? null : Convert.FromBase64String(b);
            var astc = data.indexAstc ?? FromB64(data.indexAstcBase64);
            var png = data.indexPng ?? FromB64(data.indexPngBase64);
            var palPng = data.palettePng ?? FromB64(data.palettePngBase64);
            int iw = data.indexWidth, ih = data.indexHeight;
            Color32[] index = null;
            var block = data.IsAddOn ? data.indexBlock : data.settings != null ? data.settings.indexBlock : SVCFormat.ASTC_6x6; // 追加の色違いはベースの形式
            var fmt = SVCFormats.ToTextureFormat(block);
            if (astc != null && iw > 0 && ih > 0 && astc.Length == SVCFormats.Bytes(block, iw, ih))
            {
                // その GPU で使えない形式 (PC での ASTC) を直接 new すると警告が出るので、空の画像を圧縮して器を作り、中身を差し替える
                var tex = new Texture2D(iw, ih, TextureFormat.RGBA32, false, true);
                try
                {
                    EditorUtility.CompressTexture(tex, fmt, 0);
                    tex.LoadRawTextureData(astc);
                    index = tex.GetPixels32();
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(tex);
                }
            }

            if (index == null && png != null) index = data.IndexPixels(out iw, out ih);
            if (index == null) return null;
            var palette = data.plain || palPng == null ? null : TextureUtil.DecodePng(palPng, out _, out _);
            var dice = data.IsDiced ? SpriteVariantBuilder.DiceLayout.FromData(data) : null;
            DecodedSets.Remove(data);
            var made = new Decoded { of = of, index = index, palette = palette, dice = dice, iw = iw, ih = ih };
            DecodedSets.Add(data, made);
            return made;

            // 配列・文字列は同じ物か、大きさ・形式は同じ値か
            bool Same(object[] a, object[] b)
            {
                for (int i = 0; i < a.Length; i++)
                    if (!(a[i] is ValueType ? Equals(a[i], b[i]) : ReferenceEquals(a[i], b[i]))) return false;
                return true;
            }
        }

        /// <summary>
        /// 色違い k の描画結果 (ストレートアルファ。元画像の scale 倍の大きさ): .svcset のインデックス (圧縮済みを展開)・パレット・並べ方から、
        /// シェーダーと同じ計算で描く。scale &gt; 1 なら、拡大して表示したときの見た目 (テクセルの間のバイリニア)。
        /// 縮小して作ったセットは、元画像の大きさで描く (表示の大きさは元画像と同じなので)。workScale なら作業用の画像の画素ごとに描く。
        /// </summary>
        internal static Color32[] RenderVariant(SvcSetData data, int k, int scale, out int outW, out int outH, bool workScale = false)
        {
            outW = outH = 0;
            var ready = DecodedOf(data);
            if (ready == null) return null;
            var (index, palette, dice, iw, ih) = (ready.index, ready.palette, ready.dice, ready.iw, ready.ih);
            var r = data.report;
            var ir = r.indexRect;
            var raw = k < data.sourcePaths.Length ? SVCInspectorGUI.RawSource(data.sourcePaths[k]) : null;
            // 縮小率 (0 以下は 1)。元画像の座標 × 縮小率 = 縮小した画像の座標
            float ds = workScale || r.downscale <= 0f || r.downscale >= 0.999f ? 1f : r.downscale;
            int sw = raw != null ? raw.width : Mathf.RoundToInt(r.sourceWidth / ds), sh = raw != null ? raw.height : Mathf.RoundToInt(r.sourceHeight / ds);
            int ox = r.alignOffsets != null && r.alignOffsets.Length >= k * 2 + 2 ? r.alignOffsets[k * 2] : 0;
            int oy = r.alignOffsets != null && r.alignOffsets.Length >= k * 2 + 2 ? r.alignOffsets[k * 2 + 1] : 0;
            // 実際の倍率は画素数を整数に丸めた分だけ設定と違い、縦と横でも違う (設定の値で描くと端でずれ、輪郭の誤差になる)
            float dx = Downscaler.Ratio(sw, ds), dy = Downscaler.Ratio(sh, ds);
            scale = Math.Max(1, scale);
            int W = sw * scale, H = sh * scale;
            var pos = new float[W * H * 2];
            var mapPos = data.IsShared ? new float[W * H * 2] : null; // カラーシフト: 地図を読む位置
            var bil = dice?.bilinear == null ? null : new bool[W * H];
            // サブアセットのすき間に広げた端の画素は、Sprite では描かれない
            var cells = data.HasParts ? Enumerable.Range(0, data.parts.Length).Select(n => SubAssets.WorkRect(data, n)).ToArray() : null;
            System.Threading.Tasks.Parallel.For(0, H, y =>
            {
                for (int x = 0; x < W; x++)
                {
                    int i = (y * W + x) * 2;
                    pos[i] = -1;
                    if (mapPos != null) mapPos[i] = -1;
                    // 作業用の画像の連続座標 (画素の中心 = 整数 + 0.5)
                    float wxc = (x + 0.5f) / scale * dx + ox - ir.x, wyc = (y + 0.5f) / scale * dy + oy - ir.y;
                    int wx = (int)Math.Floor(wxc), wy = (int)Math.Floor(wyc);
                    if (wx < 0 || wy < 0 || wx >= ir.width || wy >= ir.height) continue;
                    if (cells != null && !Array.Exists(cells, c => c.Contains(new Vector2(wxc, wyc)))) continue;
                    if (dice != null)
                    {
                        int rr = dice.RectOf(wx, wy, k);
                        if (rr < 0) continue;
                        if (mapPos != null && !data.IsOwnBlock(rr)) (mapPos[i], mapPos[i + 1]) = (wxc, wyc);
                        if (bil != null) bil[y * W + x] = data.IsBilinear(rr);
                        var ap = SpriteVariantBuilder.DiceLayout.AtlasPoint(dice.rects, rr, wxc, wyc);
                        pos[i] = ap.x;
                        pos[i + 1] = ap.y;
                    }
                    else
                    {
                        pos[i] = wxc;
                        pos[i + 1] = wyc;
                    }
                }
            });

            var src = new Quality.ReconSource(pos, iw, ih, index, palette, data.gridSize) { snap = data.settings != null && data.settings.snapPaletteCoords, point = data.settings != null && data.settings.filterMode == SVCFilter.Point, easu = data.settings != null && data.settings.filterMode == SVCFilter.Easu, easuMaxScale = data.EasuScale, bilinear = bil == null ? null : new[] { bil, } };
            outW = W;
            outH = H;
            var img = Quality.ReconImage(W, H, src, k, 0, 0, W, H);
            if (data.IsShared) SpriteVariantBuilder.SharedMap.ApplyTo(data, k, img, mapPos, W);
            return img;
        }
    }
}
