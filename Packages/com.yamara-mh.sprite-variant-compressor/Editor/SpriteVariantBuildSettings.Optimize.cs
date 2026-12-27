using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    // 画像の最適加工の値をまとめて扱う所と、0.108 までの設定 (0〜100 の度合い) の読み替え
    public sealed partial class SpriteVariantBuildSettings : ISerializationCallbackReceiver
    {
        /// <summary>この値以上なら、その処理をしない (大きいほど弱い項目)。</summary>
        public const float StrayOff = 100f, SpotOff = 10f, SeamOff = 10f;

        /// <summary>最適加工の項目 (SetOptimize・OptimizeValues と同じ順)。</summary>
        internal static readonly string[] OptimizeFields =
        {
            nameof(optimizeSmoothDeltaE), nameof(optimizeFlatDeltaE), nameof(optimizeMirrorDeltaE), nameof(optimizeStrayDeltaE),
            nameof(optimizeRedrawPixels), nameof(optimizeSpotDeltaE), nameof(optimizeSeamDeltaE),
        };

        /// <summary>しないときの値 (OptimizeFields の順)。</summary>
        static readonly float[] OptimizeOff = { 0, 0, 0, StrayOff, 0, SpotOff, SeamOff };

        internal bool RemovesStray => optimizeEnabled && optimizeStrayDeltaE < StrayOff;
        internal bool SoftensSpots => optimizeEnabled && optimizeSpotDeltaE < SpotOff;
        internal bool HarmonizesSeams => optimizeEnabled && optimizeSeamDeltaE < SeamOff;
        /// <summary>並べ方を決める前の加工をする。</summary>
        internal bool OptimizesSource => optimizeEnabled && (optimizeSmoothDeltaE > 0 || optimizeFlatDeltaE > 0 || optimizeMirrorDeltaE > 0 || RemovesStray);
        /// <summary>並べ方を決めたあとの描き直しをする。</summary>
        internal bool OptimizesLayout => optimizeEnabled && (optimizeRedrawPixels > 0 || SoftensSpots);
        /// <summary>最適加工を 1 つでもする。</summary>
        internal bool Optimizes => OptimizesSource || OptimizesLayout || HarmonizesSeams;

        internal float[] OptimizeValues
        {
            get => new[] { optimizeSmoothDeltaE, optimizeFlatDeltaE, optimizeMirrorDeltaE, optimizeStrayDeltaE, optimizeRedrawPixels, optimizeSpotDeltaE, optimizeSeamDeltaE };
            set
            {
                optimizeSmoothDeltaE = value[0];
                optimizeFlatDeltaE = value[1];
                optimizeMirrorDeltaE = value[2];
                optimizeStrayDeltaE = value[3];
                optimizeRedrawPixels = Mathf.RoundToInt(value[4]);
                optimizeSpotDeltaE = value[5];
                optimizeSeamDeltaE = value[6];
            }
        }

        /// <summary>全体の強さ (0〜1。0 = しない) を、処理ごとの値にする (OptimizeFields の順)。値の決め方は、0.108 までの「最適加工度」(÷ 100) と同じ。</summary>
        static float[] OptimizeAt(float strength)
        {
            if (strength <= 0) return (float[])OptimizeOff.Clone();
            float s = Mathf.Clamp01(strength), t = Mathf.Clamp01((s - 0.01f) / 0.99f);
            return new[] { 1.5f + 10f * s, 2f * s, 1f + 4f * s, 100f - 87f * t, Mathf.Max(1, Mathf.Round(10.24f * s)), 10f - 9f * t, 10f - 9f * t }
                .Select(v => (float)Math.Round(v, 2)).ToArray();
        }

        /// <summary>処理ごとの値から全体の強さに戻す (0 = その処理をしない)。</summary>
        static float StrengthOf(int i, float v) => i switch
        {
            0 => v <= 0 ? 0 : Mathf.Clamp((v - 1.5f) / 10f, 0.01f, 1f),
            1 => Mathf.Clamp01(v / 2f),
            2 => v <= 0 ? 0 : Mathf.Clamp((v - 1f) / 4f, 0.01f, 1f),
            3 => v >= StrayOff ? 0 : Mathf.Clamp(0.01f + 0.99f * (100f - v) / 87f, 0.01f, 1f),
            4 => Mathf.Clamp01(v / 10.24f),
            _ => v >= SpotOff ? 0 : Mathf.Clamp(0.01f + 0.99f * (10f - v) / 9f, 0.01f, 1f),
        };

        /// <summary>最適加工をまとめて決める (strength 0〜1、0 = しない)。</summary>
        internal void SetOptimize(float strength) => OptimizeValues = OptimizeAt(strength);

        /// <summary>7 項目がどれも「しない」なら、有効・無効のチェックもオフにそろえる。自動調整がオンなら、7 項目は試した結果なので、利用者が決めたチェックは変えない。</summary>
        internal void NormalizeOptimize()
        {
            if (!autoTune && !Optimizes && (lockedFields == null || !lockedFields.Contains(nameof(optimizeEnabled)))) optimizeEnabled = false;
        }

        /// <summary>最適加工をしない (locked の項目は変えない)。</summary>
        internal void TurnOffOptimize(Func<string, bool> locked)
        {
            var v = OptimizeValues;
            for (int i = 0; i < v.Length; i++)
                if (!locked(OptimizeFields[i])) v[i] = OptimizeOff[i];
            OptimizeValues = v;
        }

        /// <summary>最適加工の全体の強さの目安 (0〜1。している処理の平均)。</summary>
        internal float OptimizeStrength
        {
            get
            {
                var on = OptimizeValues.Select((v, i) => StrengthOf(i, v)).Where(v => v > 0).ToList();
                return on.Count > 0 ? on.Average() : 0;
            }
        }

        /// <summary>最適加工を、している処理だけ add ずつ強める・弱める (上限 max。1 つもしていなければ全部を add にする)。</summary>
        internal void ShiftOptimize(float add, float max = 1f)
        {
            if (!Optimizes)
            {
                SetOptimize(Mathf.Min(add, max));
                return;
            }

            var v = OptimizeValues;
            for (int i = 0; i < v.Length; i++)
            {
                float s = StrengthOf(i, v[i]);
                if (s <= 0 || add > 0 && s >= max) continue;
                v[i] = OptimizeAt(Mathf.Min(s + add, max))[i];
            }

            OptimizeValues = v;
        }

        /// <summary>設定の一覧・ログに出す短い表記。</summary>
        internal string OptimizeLabel => !Optimizes ? "0" : string.Join("/", OptimizeValues.Select(v => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));

        // ------------------------------------------------------------------ 0.108 までの設定の読み替え
        // 古い .svcset・プリセット・外部ツールの JSON にある値だけがここに入り、読み込んだ直後に今の項目へ移して −1 に戻す
        [HideInInspector] public int rdoLz4 = -1, optimizeImage = -1;

        internal static bool IsLegacyField(string name) => name == nameof(rdoLz4) || name == nameof(optimizeImage);

        /// <summary>0.108 までの RDO の度合い (0〜100) を ΔE にする。灰色の画素で、増えてよい誤差が同じになる値。</summary>
        static float RdoFromLegacy(float v) => (float)Math.Round(Mathf.Clamp(v, 0f, 100f) * 0.0258f, 2);

        public void OnBeforeSerialize() { }

        public void OnAfterDeserialize()
        {
            if (rdoLz4 >= 0)
            {
                rdoDeltaE = RdoFromLegacy(rdoLz4);
                rdoLz4 = -1;
            }

            if (optimizeImage >= 0)
            {
                SetOptimize(optimizeImage / 100f);
                optimizeEnabled = true;
                optimizeImage = -1;
            }

            NormalizeOptimize();

            if (lockedFields != null && lockedFields.Any(IsLegacyField))
            {
                if (lockedFields.Remove(nameof(rdoLz4))) lockedFields.Add(nameof(rdoDeltaE));
                if (lockedFields.Remove(nameof(optimizeImage))) lockedFields.AddRange(OptimizeFields);
                lockedFields = lockedFields.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            }

            if (autoBounds != null && autoBounds.Any(b => b != null && IsLegacyField(b.field)))
            {
                var list = new List<SVCAutoBound>();
                foreach (var b in autoBounds)
                    if (b.field == nameof(rdoLz4)) list.Add(new SVCAutoBound { field = nameof(rdoDeltaE), upper = b.upper, value = RdoFromLegacy(b.value) });
                    else if (b.field == nameof(optimizeImage))
                    {
                        var v = OptimizeAt(b.value / 100f);
                        // 大きいほど弱い項目は、下限と上限が入れ替わる
                        for (int i = 0; i < v.Length; i++)
                            list.Add(new SVCAutoBound { field = OptimizeFields[i], upper = b.upper != OptimizeOff[i] > 0, value = v[i] });
                    }
                    else list.Add(b);
                autoBounds = list;
            }
        }
    }
}
