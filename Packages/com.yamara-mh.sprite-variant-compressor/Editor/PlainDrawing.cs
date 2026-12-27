using System.Collections.Generic;
using System.Linq;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 「単純描画 (パレット不使用)」を使えるか。色違いが 1 つのとき (画像 1 枚か、サブアセットの正規表現で全部が別々の Sprite になるとき) だけ使える。
    /// 使えないのにオンなら、オフとして作り、保存する設定はオンのままにする (画像を減らせば、そのまま効く)。
    /// </summary>
    internal static class PlainDrawing
    {
        /// <summary>この色違いの数で、単純描画にできるか。</summary>
        internal static bool Possible(SpriteVariantBuildSettings s, int variants) => variants == 1 && !s.HasBase;

        /// <summary>単純描画にできないのにオンなら、オフにした設定を返す (s は変えない)。元の値は Restore で戻せる。</summary>
        internal static SpriteVariantBuildSettings Resolve(SpriteVariantBuildSettings s, int variants)
        {
            if (!s.noVariants || Possible(s, variants)) return s;
            var r = s.Clone();
            r.noVariants = false;
            r.askedPlain = true;
            return r;
        }

        /// <summary>Resolve で変えた値を、利用者が決めた値に戻したもの (.svcset に保存する設定・ハッシュ)。</summary>
        internal static SpriteVariantBuildSettings AsAsked(SpriteVariantBuildSettings s)
        {
            if (!s.askedPlain) return s;
            var r = s.Clone();
            r.noVariants = true;
            r.askedPlain = false;
            return r;
        }

        static string s_key;
        static int s_count;

        /// <summary>画像の名前とサブアセットの正規表現から決まる、色違いの数 (正規表現が使えなければ 0)。画面から毎回呼ぶので、最後の答えを覚える。</summary>
        internal static int VariantCount(IList<string> names, string pattern)
        {
            if (string.IsNullOrEmpty(pattern) || names.Count == 0) return names.Count;
            string key = pattern + "\n" + string.Join("\n", names);
            if (key == s_key) return s_count;
            var t = SubAssets.Parse(names, pattern);
            s_count = t.error != null ? 0 : t.groups.Length;
            s_key = key;
            return s_count;
        }

        /// <summary>オンなのに単純描画にできない理由 (できる・オフなら null)。</summary>
        internal static string Problem(SpriteVariantBuildSettings s, int variants)
        {
            if (!s.noVariants || Possible(s, variants)) return null;
            string why = s.HasBase ? SVCLoc.T("「追加の色違い」は、ベースのセットのインデックスとパレットで描くため", "add-on variants are drawn with the base set's index and a palette")
                : variants == 0 ? SVCLoc.T("サブアセットの正規表現で画像を分けられず、色違いの数が分からないため", "the sub-asset regex can't split the images, so the number of variants is unknown")
                : SVCLoc.T($"色違いが {variants} つあるため", $"there are {variants} color variants");
            string fix = s.HasBase || variants == 0 ? ""
                : SVCLoc.T("\n色違いではなく別々の絵なら、「サブアセットの正規表現」を ^(?<sub>.+)$ にすると、1 枚ずつ別の Sprite になり、単純描画を使えます。",
                    "\nIf they are separate pictures rather than variants, set \"Sub-asset regex\" to ^(?<sub>.+)$: each becomes its own sprite and simple drawing works.");
            return SVCLoc.T($"単純描画は使えません: {why}。このままビルドすると、パレット (またはカラーシフト) で作ります。", $"Simple drawing can't be used: {why}. Building now uses a palette (or Color Shift).") + fix;
        }
    }
}
