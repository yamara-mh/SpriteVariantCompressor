using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>色違いの持ち方。</summary>
    public enum SVCColorMethod
    {
        Auto = 0,    // 絵を見て、カラーパレット・カラーシフトのどちらかに決める (既定)
        Palette = 1, // カラーパレット: 番号の絵 1 枚 + 色違いごとのパレット (衣装の色替えなど)
        Shift = 2,   // カラーシフト: 基準の絵 1 枚 + 色の変化の粗い地図 + 絵ごとの専用のブロック (背景の朝・昼・夜など)
    }

    /// <summary>「色違いの持ち方」が自動判定のときに、カラーパレット・カラーシフトのどちらで作るかを決める。</summary>
    internal static class ColorMethod
    {
        // カラーパレットの 256 色で描いたときの色の差 (小さくした絵の ΔE の平均) がこれを超えたら、色が足りないとみなす。
        // 試した絵では、衣装・小物・柄の背景が 0.2〜0.5 (パレットの方が小さく、画質も同じくらい)、風景などの背景が 0.9〜2.0 (カラーシフトの方が 1〜5 dB きれい)
        const float PaletteLimit = 0.7f;
        // 小さくした絵で、カラーシフト区画で表せないブロックの割合の上限。これより多いとカラーシフトでも小さくならない
        const float OwnLimit = 0.35f;
        const int JudgeWidth = 320, JudgeHeight = 700, Colors = 256, MinSolid = 1024;

        [Serializable]
        internal sealed class Verdict
        {
            public bool shift;
            public string ja, en;
            public string Reason => SVCLoc.T(ja, en);
        }

        static readonly Dictionary<string, Verdict> Cache = new Dictionary<string, Verdict>();
        static readonly HashSet<string> Waiting = new HashSet<string>();
        const string SessionPrefix = "SpriteVariantCompressor.ColorMethod3.";

        /// <summary>
        /// 自動判定を済ませた設定を返す (s は変えない)。自動でカラーシフトになったときは、固定していなければ拡大記録・最適加工を使わない
        /// (時間と容量のわりに画質が上がらない)。元の値は AsAsked で戻せる。
        /// </summary>
        internal static SpriteVariantBuildSettings Resolve(SpriteVariantBuildSettings s, IList<string> paths)
        {
            if (s.useShift.HasValue) return s;
            var r = s.Clone();
            if (s.HasBase)
            {
                // 追加の色違いは、ベースと同じ持ち方
                r.useShift = BaseIsShift(s.baseSetGuid);
                return r;
            }

            r.useShift = paths.Count > 1 && (s.AsksShift || s.EffectiveMethod == SVCColorMethod.Auto && Judge(paths, s).shift);
            if (r.useShift.Value && !s.AsksShift)
            {
                bool Locked(string f) => s.lockedFields != null && s.lockedFields.Contains(f) || s.keepFields != null && s.keepFields.Contains(f);
                (r.askedMagnify, r.askedOptimize) = (s.magnifyComplexAreas, s.OptimizeValues);
                if (!Locked(nameof(s.magnifyComplexAreas))) r.magnifyComplexAreas = false;
                if (!Locked(nameof(s.optimizeEnabled))) r.TurnOffOptimize(Locked);
            }

            return r;
        }

        /// <summary>追加の色違いのベース (をたどった一番元) が、カラーシフトのセットか。</summary>
        internal static bool BaseIsShift(string guid)
        {
            for (int depth = 0; depth < 8; depth++)
            {
                var d = SvcSetFile.ReadCached(AssetDatabase.GUIDToAssetPath(guid));
                if (d == null) return false;
                if (!d.IsAddOn) return d.IsShared;
                guid = d.baseSetGuid;
            }

            return false;
        }

        /// <summary>Resolve で変えた項目を、利用者が決めた値に戻したもの (.svcset に保存する設定)。</summary>
        internal static SpriteVariantBuildSettings AsAsked(SpriteVariantBuildSettings s)
        {
            var r = s.Clone();
            r.useShift = null;
            if (s.askedMagnify.HasValue) r.magnifyComplexAreas = s.askedMagnify.Value;
            if (s.askedOptimize != null) r.OptimizeValues = s.askedOptimize;
            r.askedMagnify = null;
            r.askedOptimize = null;
            return r;
        }

        static string Key(IList<string> paths)
        {
            var h = new Hash128();
            foreach (var p in paths) h.Append(AssetDatabase.AssetPathToGUID(p) + AssetDatabase.GetAssetDependencyHash(p));
            return h.ToString();
        }

        /// <summary>画面用: 判定が済んでいれば返す。まだなら null を返して、描き終わってから判定する。</summary>
        internal static Verdict Peek(IList<string> paths, SpriteVariantBuildSettings s)
        {
            if (paths.Count < 2 || paths.Any(string.IsNullOrEmpty)) return null;
            if (Quick(paths, s) is Verdict q) return q;
            string key = Key(paths);
            if (Find(key) is Verdict v) return v;
            if (Waiting.Add(key))
            {
                var copy = paths.ToArray();
                EditorApplication.delayCall += () =>
                {
                    try { Judge(copy, s); }
                    catch (Exception e)
                    {
                        Cache[key] = new Verdict { ja = "画像を読めないため", en = "the images could not be read" };
                        Debug.LogException(e);
                    }

                    Waiting.Remove(key);
                    UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
                };
            }

            return null;
        }

        static Verdict Find(string key)
        {
            if (Cache.TryGetValue(key, out var v)) return v;
            string json = SessionState.GetString(SessionPrefix + key, "");
            return json.Length == 0 ? null : Cache[key] = JsonUtility.FromJson<Verdict>(json);
        }

        /// <summary>絵を見なくても決まるとき。</summary>
        static Verdict Quick(IList<string> paths, SpriteVariantBuildSettings s)
        {
            if (!string.IsNullOrEmpty(s.subAssetPattern)) return new Verdict { ja = "複数の Sprite を入れるセットのため", en = "the set holds several sprites" };
            if (paths.Count > SpriteVariantBuilder.SharedMaxVariants)
                return new Verdict { ja = $"{SpriteVariantBuilder.SharedMaxVariants} 枚より多いため", en = $"more than {SpriteVariantBuilder.SharedMaxVariants} images" };
            return null;
        }

        internal static Verdict Judge(IList<string> paths, SpriteVariantBuildSettings s)
        {
            if (Quick(paths, s) is Verdict q) return q;
            string key = Key(paths);
            if (Find(key) is Verdict v) return v;
            v = Look(paths);
            Cache[key] = v;
            SessionState.SetString(SessionPrefix + key, JsonUtility.ToJson(v));
            return v;
        }

        static Verdict Look(IList<string> paths)
        {
            int K = paths.Count, W = 0, H = 0, w = 0, h = 0;
            var rgb = new float[K][];
            var al = new float[K][];
            var full = new Color32[K][];
            for (int k = 0; k < K; k++)
            {
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(paths[k]) ?? throw new ArgumentException(SVCLoc.T("画像が見つかりません: ", "Image not found: ") + paths[k]);
                var px = full[k] = TextureUtil.ReadSourcePixels(tex, out int pw, out int ph);
                if (k == 0)
                {
                    (W, H) = (pw, ph);
                    float f = Mathf.Min(1f, Mathf.Min(JudgeWidth / (float)W, JudgeHeight / (float)H));
                    (w, h) = (Math.Max(1, Mathf.RoundToInt(W * f)), Math.Max(1, Mathf.RoundToInt(H * f)));
                }
                else if (pw != W || ph != H) return new Verdict { ja = "大きさの違う画像があるため", en = "the images differ in size" };

                rgb[k] = SpriteVariantBuilder.Shrink(SpriteVariantBuilder.ToRgb(px), SpriteVariantBuilder.ToAlpha(px), W, H, w, h, out al[k]);
            }

            // 大部分が同じ絵 (トランプなど): 共通の絵 1 枚と、使い回す色違い特有のブロックで描く
            bool many = K > SvcSetData.NarrowVariants;
            Verdict Common() => SpriteVariantBuilder.CommonPicture(full, W, H, out float same) == null ? null
                : new Verdict { shift = true, ja = $"絵の大部分が同じで ({same:P0})、違う箇所の同じ絵を使い回せるため", en = $"most of each image is the same ({same:P0}), and repeated pictures in the rest can be reused" };
            if (many)
                return Common() ?? new Verdict { ja = $"{SvcSetData.NarrowVariants} 枚より多いため", en = $"more than {SvcSetData.NarrowVariants} images" };
            if (w < 32 || h < 32) return new Verdict { ja = "小さい画像のため", en = "the images are small" };
            var lab = rgb.Select(p => BurstOps.Lab(ToBytes(p))).ToArray();
            // 色数は、どの絵でも半分以上不透明な画素で調べる
            var solid = Enumerable.Range(0, w * h).Where(i => al.All(a => a[i] >= 0.5f)).ToArray();
            if (solid.Length < MinSolid) return new Verdict { ja = "透明でない箇所が少ないため", en = "too little of the images is opaque" };
            float pal = PaletteError(lab, solid);
            if (pal <= PaletteLimit)
                return new Verdict { ja = $"パレットの色数で足りるため (色の差の目安 ΔE {pal:0.0})", en = $"the palette has enough colors (estimated ΔE {pal:0.0})" };
            if (Common() is Verdict c) return c;
            float own = OwnShare(rgb, lab, al, w, h);
            return own <= OwnLimit
                ? new Verdict { shift = true, ja = $"色が多くパレットでは足りず (ΔE {pal:0.0})、絵の違いは色の変化で表せるため", en = $"too many colors for a palette (ΔE {pal:0.0}), and the images differ mostly by color changes" }
                : new Verdict { ja = $"絵どうしの違いが大きく ({own:P0})、カラーシフトでも小さくならないため", en = $"the images differ too much ({own:P0}) for color shift to save size" };
        }

        static Color32[] ToBytes(float[] p)
        {
            var o = new Color32[p.Length / 3];
            byte B(float v) => (byte)(Mathf.Clamp01(v) * 255f + 0.5f);
            for (int i = 0; i < o.Length; i++) o[i] = new Color32(B(p[i * 3]), B(p[i * 3 + 1]), B(p[i * 3 + 2]), 255);
            return o;
        }

        /// <summary>全部の色違いの色を並べた組を 256 個にまとめたときの、色の差の平均 (ΔE)。パレットで描いたときの誤差の目安。</summary>
        static float PaletteError(float[][] lab, int[] pixels)
        {
            int n = pixels.Length, K = lab.Length, D = K * 3, M = Math.Min(n, 6000);
            var rnd = new System.Random(1);
            var x = new float[M * D];
            for (int i = 0; i < M; i++)
            {
                int p = pixels[M == n ? i : rnd.Next(n)];
                for (int k = 0; k < K; k++) Array.Copy(lab[k], p * 3, x, i * D + k * 3, 3);
            }

            float Dist(float[] a, int i, float[] b, int j)
            {
                float s = 0;
                for (int c = 0; c < D; c++)
                {
                    float d = a[i * D + c] - b[j * D + c];
                    s += d * d;
                }

                return s;
            }

            // k-means++ で選んでから、12 回ならす
            int C = Math.Min(Colors, M);
            var cen = new float[C * D];
            var near = Enumerable.Repeat(float.MaxValue, M).ToArray();
            int pick = rnd.Next(M);
            for (int c = 0; c < C; c++)
            {
                Array.Copy(x, pick * D, cen, c * D, D);
                double sum = 0;
                for (int i = 0; i < M; i++)
                {
                    near[i] = Math.Min(near[i], Dist(x, i, cen, c));
                    sum += near[i];
                }

                double t = rnd.NextDouble() * sum;
                pick = 0;
                while (pick < M - 1 && (t -= near[pick]) > 0) pick++;
            }

            var at = new int[M];
            for (int it = 0; it <= 12; it++)
            {
                Parallel.For(0, M, i =>
                {
                    float best = float.MaxValue;
                    for (int c = 0; c < C; c++)
                    {
                        float d = Dist(x, i, cen, c);
                        if (d < best) (best, at[i]) = (d, c);
                    }
                });
                if (it == 12) break;
                var sum = new double[C * D];
                var cnt = new int[C];
                for (int i = 0; i < M; i++)
                {
                    cnt[at[i]]++;
                    for (int c = 0; c < D; c++) sum[at[i] * D + c] += x[i * D + c];
                }

                for (int c = 0; c < C; c++)
                    if (cnt[c] > 0)
                        for (int d = 0; d < D; d++) cen[c * D + d] = (float)(sum[c * D + d] / cnt[c]);
            }

            double e = 0;
            for (int i = 0; i < M; i++)
                for (int k = 0; k < K; k++)
                {
                    float s = 0;
                    for (int c = k * 3; c < k * 3 + 3; c++)
                    {
                        float d = x[i * D + c] - cen[at[i] * D + c];
                        s += d * d;
                    }

                    e += Math.Sqrt(s);
                }

            return (float)(e / M / K);
        }

        /// <summary>1 枚目にカラーシフト区画を当てて、ほかの絵を表せないブロック (ΔE の RMS が 3 を超える) の割合の平均。色の差は不透明度の分だけ、不透明度の差は × 100 で数え、どちらも透明なブロックは除く。</summary>
        static float OwnShare(float[][] rgb, float[][] lab, float[][] al, int w, int h)
        {
            const int B = 10;
            int gx = (w + B - 1) / B, gy = (h + B - 1) / B;
            double all = 0;
            for (int k = 1; k < rgb.Length; k++)
            {
                var own = new bool[gx * gy];
                int used = 0;
                for (int round = 0; round < 2; round++)
                {
                    var skip = new bool[w * h];
                    for (int i = 0; i < skip.Length; i++) skip[i] = own[i / w / B * gx + i % w / B];
                    var weight = SpriteVariantBuilder.FitWeight(skip, al[0], al[k]);
                    var map = SpriteVariantBuilder.FitMap(rgb[0], rgb[k], weight, w, h, B, true, out int nx, out int ny);
                    var p = BurstOps.Lab(ToBytes(SpriteVariantBuilder.Predict(map, nx, ny, rgb[0], w, h)));
                    var sum = new double[gx * gy];
                    var cnt = new int[gx * gy];
                    for (int i = 0; i < w * h; i++)
                    {
                        int b = i / w / B * gx + i % w / B;
                        float a0 = al[0][i], a1 = al[k][i], mean = (a0 + a1) * 0.5f, da = (a0 - a1) * 100f;
                        if (mean <= 0) continue;
                        cnt[b]++;
                        sum[b] += da * da;
                        for (int c = i * 3; c < i * 3 + 3; c++) sum[b] += (p[c] - lab[k][c]) * (double)(p[c] - lab[k][c]) * mean * mean;
                    }

                    for (int b = 0; b < own.Length; b++) own[b] = cnt[b] > 0 && Math.Sqrt(sum[b] / cnt[b]) > 3;
                    used = cnt.Count(c => c > 0);
                }

                all += own.Count(o => o) / (double)Math.Max(1, used);
            }

            return (float)(all / (rgb.Length - 1));
        }
    }
}
