using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 元画像の下ごしらえ: 輪郭と線のギザギザを、線に沿ってならす (「輪郭のギザギザをならす」)。
    /// FSR 1 (EASU) はアンチエイリアスのかかった絵を前提にしているので、階段状の輪郭は、拡大すると階段のままくっきりする。
    /// 線の向き (構造テンソル) に沿ってだけぼかすので、向きと交わる方向 (輪郭のくっきりさ) はほとんど変わらない。
    /// がたつきの目立つ所ほど強くかけるが、角や細い模様も少し丸くなる。縮小するときの EdgeSmooth と違い、半透明の輪郭 (絵のふち) もならす。
    /// </summary>
    internal static class AntiAlias
    {
        /// <summary>この向きのそろい具合からならし始め、CoherenceRange だけ上で全部かける。</summary>
        const float Coherence = 0.45f, CoherenceRange = 0.3f;
        /// <summary>がたつき (線に沿ってならすと消える分 ÷ まわりの明暗の差) がこれより大きい所をならす。</summary>
        const float Jag = 0.01f, JagRange = 0.03f;
        const float SigmaMin = 1.2f, SigmaMax = 2.6f, SigmaPerStep = 0.45f;
        const int Reach = 5;

        /// <summary>設定の強さ (追加の色違いは、ベースと同じ)。</summary>
        internal static int Strength(SpriteVariantBuildSettings s)
        {
            if (s.HasBase) s = SpriteVariantBuilder.BaseSettings(s.baseSetGuid);
            return s == null || s.filterMode == SVCFilter.Point ? 0 : Mathf.Clamp(s.sourceAntialias, 0, 100);
        }

        /// <summary>元画像 (手直しを当てたもの) をならす。サブアセットをまとめた画像は、サブアセットごとにならす (となりの絵と混ざらないように)。</summary>
        internal static Color32[] Source(Color32[] px, int W, int H, Texture2D source, SpriteVariantBuildSettings settings, int k)
        {
            int strength = Strength(settings);
            if (strength <= 0) return px;
            var keep = Retouch.Keep(W, H, settings.retouch, k);
            return SubAssets.EachPart(px, W, H, source, (p, r) =>
            {
                bool[] part = null;
                if (keep != null)
                {
                    part = new bool[r.width * r.height];
                    for (int y = 0; y < r.height; y++) Array.Copy(keep, (r.y + y) * W + r.x, part, y * r.width, r.width);
                }

                return Apply(p, r.width, r.height, strength / 100f, part);
            });
        }

        /// <summary>px (W × H、ストレートアルファ) を strength (0〜1) の強さでならす。keep = ならさない画素。変わらない画素は元の値のまま返す。</summary>
        internal static Color32[] Apply(Color32[] px, int W, int H, float strength, bool[] keep = null)
        {
            if (strength <= 0 || W < 3 || H < 3) return px;
            int n = W * H;
            var f = Downscaler.Premul(px);
            EdgeSmooth.Tensor(f, 4, W, H, 1f, 2f, out var tx, out var ty, out var co, out var en, 4);

            // 線に沿ったぼかし。3 次補間で読むので、斜めの線も線と交わる向きにはほとんどぼけない
            var blur = (float[])f.Clone();
            var lost = new float[n];
            Parallel.For(0, H, y =>
            {
                Span<float> cx = stackalloc float[4], cy = stackalloc float[4], s = stackalloc float[4];
                for (int x = 0; x < W; x++)
                {
                    int q = y * W + x;
                    if (co[q] <= Coherence || en[q] < 2e-5f) continue;
                    // 階段の段の長さ (1 / 傾き) に合わせ、浅い角度ほど広くする
                    float step = 1f / Math.Max(Math.Min(Math.Abs(tx[q]), Math.Abs(ty[q])), 0.12f);
                    float sg = Mathf.Clamp(SigmaPerStep * step, SigmaMin, SigmaMax), ws = 0;
                    s.Clear();
                    for (int i = -Reach * 2; i <= Reach * 2; i++)
                    {
                        float t = i * 0.5f, w = Mathf.Exp(-t * t / (2 * sg * sg));
                        ws += w;
                        float sx = x + t * tx[q], sy = y + t * ty[q];
                        int xa = Mathf.FloorToInt(sx), ya = Mathf.FloorToInt(sy);
                        EdgeSmooth.CatmullRom(sx - xa, cx);
                        EdgeSmooth.CatmullRom(sy - ya, cy);
                        for (int j = 0; j < 4; j++)
                        {
                            int row = Math.Min(Math.Max(ya + j - 1, 0), H - 1) * W;
                            for (int i2 = 0; i2 < 4; i2++)
                            {
                                int o = (row + Math.Min(Math.Max(xa + i2 - 1, 0), W - 1)) * 4;
                                float c = cx[i2] * cy[j] * w;
                                for (int ch = 0; ch < 4; ch++) s[ch] += f[o + ch] * c;
                            }
                        }
                    }

                    float d = 0;
                    for (int ch = 0; ch < 4; ch++)
                    {
                        float v = (blur[q * 4 + ch] = s[ch] / ws) - f[q * 4 + ch];
                        d += v * v;
                    }

                    lost[q] = d;
                }
            });

            EdgeSmooth.Smooth(ref lost, W, H, 2f);
            var spread = EdgeSmooth.Spread(f, W, H, 2f, 4);
            var res = (Color32[])px.Clone();
            Parallel.For(0, n, q =>
            {
                if (keep != null && keep[q]) return;
                float w = strength * Mathf.Clamp01((co[q] - Coherence) / CoherenceRange) * Mathf.Clamp01((lost[q] / (spread[q] + 3e-4f) - Jag) / JagRange);
                if (w <= 0) return;
                float a = Mathf.Clamp01(Mathf.Lerp(f[q * 4 + 3], blur[q * 4 + 3], w));
                // 不透明な所・透明な所を、見えないほどの半透明にしない
                if (px[q].a == 0 && a < 1.5f / 255f) return;
                if (px[q].a == 255 && a > 0.996f) a = 1;
                byte A = (byte)Mathf.RoundToInt(a * 255);
                if (A == 0)
                {
                    res[q] = default;
                    return;
                }

                byte C(int ch) => (byte)Mathf.RoundToInt(Mathf.Clamp01(Mathf.Lerp(f[q * 4 + ch], blur[q * 4 + ch], w) / a) * 255);
                res[q] = new Color32(C(0), C(1), C(2), A);
            });
            return res;
        }
    }
}
