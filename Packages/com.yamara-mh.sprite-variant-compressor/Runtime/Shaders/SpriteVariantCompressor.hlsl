#ifndef SPRITE_VARIANT_COMPRESSOR_INCLUDED
#define SPRITE_VARIANT_COMPRESSOR_INCLUDED

// URP 専用。SRP Batcher 対応のため、マテリアル値はすべて UnityPerMaterial に置き、
// どのセットでも同じシェーダーバリアント (キーワードなし) で描画する。
//
// インデックス画像: RGB = パレット X (u), A = パレット Y (v)。0..1 を [0, G-1] に対応させる。
// パレット: 幅 G, 高さ G*K。バリアント k は y = k*G .. k*G+G-1 の行。中身は乗算済みアルファの RGBA (ガンマ空間)。

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

// 色違いごとのブロック: 頂点の UV の整数部に「この四角形を描く色違い」のビット (u: 0〜9 番、v: 10〜19 番) が入っている (0 = 全部)。
// UV を元に戻し、描かない色違いなら false
bool SVC_VariantVisible(inout float2 uv, float variant)
{
    float2 hi = floor(uv * 0.5);
    uv -= hi * 2;
    uint mask = (uint)hi.x | ((uint)hi.y << 10);
    return mask == 0 || ((mask >> (uint)variant) & 1u) != 0;
}

TEXTURE2D(_MainTex);        // インデックス (整数座標で Load)
TEXTURE2D(_PaletteTex);     // パレット (バイリニア)
SAMPLER(sampler_PaletteTex);

// レイアウトは全シェーダー・全パスで同一にすること (SRP Batcher の条件)
CBUFFER_START(UnityPerMaterial)
    float4 _IndexParams;    // (幅, 高さ, 1 = 補間しない (Point), ピンチマップの点の数 (0 = 使わない))
    float4 _PaletteParams;  // (G, K, 1/G, 1/(G*K))
    half4 _Color;
    float _Variant;         // バリアント番号 (SpriteRenderer はバリアント別マテリアル、uGUI は UV1 で加算)
CBUFFER_END

inline half4 SVC_Lookup(half4 idx, float variant)
{
    float g = _PaletteParams.x;
    float u = idx.r * (g - 1.0);
    float v = idx.a * (g - 1.0);
    float2 puv = float2((u + 0.5) * _PaletteParams.z, (v + 0.5 + variant * g) * _PaletteParams.w);
    return SAMPLE_TEXTURE2D_LOD(_PaletteTex, sampler_PaletteTex, puv, 0);
}

// 1 テクセル分の色 (乗算済み, ガンマ空間)
inline half4 SVC_Texel(int2 t, float variant)
{
    t = clamp(t, int2(0, 0), int2(_IndexParams.xy) - 1);
    half4 idx = LOAD_TEXTURE2D_LOD(_MainTex, t, 0);
    half4 c;
    // パレットを使わないセット (_PaletteParams.x = 0) はインデックスに色がそのまま入っている
    UNITY_BRANCH
    if (_PaletteParams.x < 0.5) c = half4(idx.rgb * idx.a, idx.a);
    else c = SVC_Lookup(idx, variant);

    return c;
}

// ピンチマップ: インデックスの B − R = ずらす先の番号 (±交互、1 段 = 256 / steps、256 で一周。0 = 中心 = ずらさない)。
// 四角い螺旋の点の、テクセル単位のずれ (−0.5〜0.5) を返す (エディターの PinchMap.Decode / Offset と同じ計算)
float2 SVC_PinchOffset(half4 idx, float steps)
{
    float delta = round((idx.b - idx.r) * 255.0);
    delta = delta - 256.0 * floor((delta + 128.0) / 256.0); // −128〜127
    float d = round(delta * steps / 256.0);
    float q = min(d > 0 ? 2.0 * d - 1.0 : -2.0 * d, steps - 1.0);
    if (q < 0.5) return float2(0, 0);
    float rings = max(1.0, ceil((sqrt(max(2.0, steps)) - 1.0) * 0.5));
    float n = q + 1.0;
    float k = ceil((sqrt(n) - 1.0) * 0.5);
    float t = 2.0 * k + 1.0;
    float m = t * t;
    t -= 1.0;
    float2 s;
    if (n >= m - t) s = float2(k - (m - n), -k);
    else
    {
        m -= t;
        if (n >= m - t) s = float2(-k, -k + (m - n));
        else
        {
            m -= t;
            if (n >= m - t) s = float2(-k + (m - n), k);
            else s = float2(k, k - (m - n - t));
        }
    }

    return s * (0.5 / rings);
}

// 4 テクセルそれぞれをパレットで色に変換してから補間する (座標を補間すると無関係な色が混ざるため)。
// 戻り値は乗算済みアルファ。プロジェクトがリニア色空間ならリニアに変換済み。
inline half4 SVC_Sample(float2 uv, float variant)
{
    half4 c;
    UNITY_BRANCH
    if (_IndexParams.z > 0.5)
    {
        // Point: いちばん近いテクセル 1 つだけ (ドット絵向け。読み込みも 1/4)
        c = SVC_Texel((int2)floor(uv * _IndexParams.xy), variant);
    }
    else
    {
        float2 pp = uv * _IndexParams.xy;
        UNITY_BRANCH
        if (_IndexParams.w > 0.5)
        {
            // 描く画素が入るテクセルのずれだけサンプル位置をずらす
            int2 n = clamp((int2)floor(pp), int2(0, 0), int2(_IndexParams.xy) - 1);
            pp += SVC_PinchOffset(LOAD_TEXTURE2D_LOD(_MainTex, n, 0), _IndexParams.w);
        }

        float2 p = pp - 0.5;
        float2 fl = floor(p);
        float2 f = p - fl;
        int2 i0 = (int2)fl;

        half4 c00 = SVC_Texel(i0, variant);
        half4 c10 = SVC_Texel(i0 + int2(1, 0), variant);
        half4 c01 = SVC_Texel(i0 + int2(0, 1), variant);
        half4 c11 = SVC_Texel(i0 + int2(1, 1), variant);
        c = lerp(lerp(c00, c10, f.x), lerp(c01, c11, f.x), f.y);
    }

    c.a = saturate(c.a);
    c.rgb = clamp(c.rgb, 0, c.a);
    // 完全透明部に残るごく薄いアルファを除去
    c *= step(0.75 / 255.0, c.a);

#if !defined(UNITY_COLORSPACE_GAMMA)
    half3 straight = c.a > 0 ? c.rgb / c.a : 0;
    c.rgb = SRGBToLinear(straight) * c.a;
#endif
    return c;
}

// 乗算済みアルファの色に頂点カラー (ストレート) を掛ける
inline half4 SVC_Tint(half4 c, half4 tint)
{
    c.rgb *= tint.rgb * tint.a;
    c.a *= tint.a;
    return c;
}

#endif
