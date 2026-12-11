#ifndef SPRITE_VARIANT_COMPRESSOR_INCLUDED
#define SPRITE_VARIANT_COMPRESSOR_INCLUDED

// URP 専用。SRP Batcher 対応のため、マテリアル値はすべて UnityPerMaterial に置き、
// どのセットでも同じシェーダーバリアント (キーワードなし) で描画する。
//
// インデックス画像: RGB = パレット X (u), A = パレット Y (v)。0..1 を [0, G-1] に対応させる。
// パレット: 幅 G, 高さ G*K (圧縮したパレットは 1 段を S × S (S = G をブロックの倍数に広げた大きさ) にして、幅 S, 高さ S*K)。バリアント k は y = k*S .. k*S+G-1 の行。中身は乗算済みアルファの RGBA (ガンマ空間)。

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

TEXTURE2D(_MainTex);        // インデックス (整数座標で Load、または Gather。ポイント・クランプ)
SAMPLER(sampler_MainTex);
TEXTURE2D(_PaletteTex);     // パレット (バイリニア)
SAMPLER(sampler_PaletteTex);

// レイアウトは全シェーダー・全パスで同一にすること (SRP Batcher の条件)
CBUFFER_START(UnityPerMaterial)
    float4 _IndexParams;    // (幅, 高さ, 補間: 0 = バイリニア、1 = ポイント、2 = 三角形, フラグ SVC_FLAG_*)
    float4 _PaletteParams;  // (G, K, 1/テクスチャの幅, 1/テクスチャの高さ)。圧縮したパレットは段ごとに広げてある (段の間隔 = 高さ / K)
    half4 _Color;
    float _Variant;         // バリアント番号 (SpriteRenderer はバリアント別マテリアル、uGUI は UV1 で加算)
CBUFFER_END

// _IndexParams.w のフラグ (マテリアルごとの定数なので分岐しても負荷はほぼ増えない)
#define SVC_FLAG_SNAP     1u  // パレットを読む位置を整数 (マスの中心) に丸める

inline uint SVC_Flags() { return (uint)_IndexParams.w; }

// インデックスの X (r), Y (a) からパレットの色 (乗算済み) を読む
inline half4 SVC_Lookup2(half r, half a, float variant)
{
    float g = _PaletteParams.x;
    float2 uv = float2(r, a) * (g - 1.0);
    if ((SVC_Flags() & SVC_FLAG_SNAP) != 0u) uv = floor(uv + 0.5);
    // 段の間隔 (無圧縮なら G、圧縮なら G をブロックの倍数に広げたもの)
    float stride = floor(1.0 / (_PaletteParams.w * _PaletteParams.y) + 0.5);
    float2 puv = float2((uv.x + 0.5) * _PaletteParams.z, (uv.y + 0.5 + variant * stride) * _PaletteParams.w);
    return SAMPLE_TEXTURE2D_LOD(_PaletteTex, sampler_PaletteTex, puv, 0);
}

inline half4 SVC_Lookup(half4 idx, float variant) { return SVC_Lookup2(idx.r, idx.a, variant); }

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

inline half4 SVC_Bilerp(half4 c00, half4 c10, half4 c01, half4 c11, float2 f)
{
    return lerp(lerp(c00, c10, f.x), lerp(c01, c11, f.x), f.y);
}

// 4 テクセルそれぞれをパレットで色に変換してから補間する (座標を補間すると無関係な色が混ざるため)。
// 戻り値は乗算済みアルファ。プロジェクトがリニア色空間ならリニアに変換済み。
inline half4 SVC_Sample(float2 uv, float variant)
{
    uint flags = SVC_Flags();
    float2 p = uv * _IndexParams.xy - 0.5;
    // 微分は分岐の前に求める (1 画面画素あたりのテクセル数)
    float2 fw = fwidth(p);
    float2 fl = floor(p);
    float2 f = p - fl;
    int2 i0 = (int2)fl;

    // 1 テクセルだけで足りる: ポイント / 大きく縮小した表示 (1 画面画素に 3 テクセル以上。ミップマップが無いので
    // 混ぜてもちらつきはほとんど減らない) / 重みがちょうど 0 (等倍で画素の中心に合っているときなど)
    bool single = (_IndexParams.z > 0.5 && _IndexParams.z < 1.5)
                  || max(fw.x, fw.y) >= 3.0
                  || all(f == 0);

    half4 c;
    UNITY_BRANCH
    if (single)
    {
        c = SVC_Texel((int2)floor(p + 0.5), variant);
    }
    else if (_IndexParams.z > 1.5)
    {
        // 三角形: 4 テクセルの正方形を対角線 (左下-右上) で 2 つに分け、点を含む三角形の 3 頂点だけで混ぜる (読み込みは 3/4)
        half4 c00 = SVC_Texel(i0, variant);
        half4 c11 = SVC_Texel(i0 + int2(1, 1), variant);
        UNITY_BRANCH
        if (f.x >= f.y)
        {
            half4 c10 = SVC_Texel(i0 + int2(1, 0), variant);
            c = c00 * (1 - f.x) + c10 * (f.x - f.y) + c11 * f.y;
        }
        else
        {
            half4 c01 = SVC_Texel(i0 + int2(0, 1), variant);
            c = c00 * (1 - f.y) + c01 * (f.y - f.x) + c11 * f.x;
        }
    }
    else if (_PaletteParams.x < 0.5)
    {
        c = SVC_Bilerp(SVC_Texel(i0, variant), SVC_Texel(i0 + int2(1, 0), variant),
                      SVC_Texel(i0 + int2(0, 1), variant), SVC_Texel(i0 + int2(1, 1), variant), f);
    }
    else
    {
        // インデックスの X・Y を 4 テクセルぶん読む (順番は Gather と同じ: x = (0,1), y = (1,1), z = (1,0), w = (0,0))
        half4 rr, aa;
#if defined(PLATFORM_SUPPORT_GATHER) && SHADER_TARGET >= 45
        float2 guv = (fl + 1.0) / _IndexParams.xy;
        rr = GATHER_RED_TEXTURE2D(_MainTex, sampler_MainTex, guv);
        aa = GATHER_ALPHA_TEXTURE2D(_MainTex, sampler_MainTex, guv);
#else
        int2 mx = int2(_IndexParams.xy) - 1;
        half4 t00 = LOAD_TEXTURE2D_LOD(_MainTex, clamp(i0, 0, mx), 0);
        half4 t10 = LOAD_TEXTURE2D_LOD(_MainTex, clamp(i0 + int2(1, 0), 0, mx), 0);
        half4 t01 = LOAD_TEXTURE2D_LOD(_MainTex, clamp(i0 + int2(0, 1), 0, mx), 0);
        half4 t11 = LOAD_TEXTURE2D_LOD(_MainTex, clamp(i0 + int2(1, 1), 0, mx), 0);
        rr = half4(t01.r, t11.r, t10.r, t00.r);
        aa = half4(t01.a, t11.a, t10.a, t00.a);
#endif
        // 4 つとも同じ (ベタ塗りの所) なら、パレットは 1 回だけ読めばよい。丸めるなら丸めた位置が同じかで比べる
        float4 kr = rr, ka = aa;
        if ((flags & SVC_FLAG_SNAP) != 0u)
        {
            float gm = _PaletteParams.x - 1.0;
            kr = floor(rr * gm + 0.5);
            ka = floor(aa * gm + 0.5);
        }
        UNITY_BRANCH
        if (all(kr == kr.wwww) && all(ka == ka.wwww))
        {
            c = SVC_Lookup2(rr.w, aa.w, variant);
        }
        else
        {
            c = SVC_Bilerp(SVC_Lookup2(rr.w, aa.w, variant), SVC_Lookup2(rr.z, aa.z, variant),
                          SVC_Lookup2(rr.x, aa.x, variant), SVC_Lookup2(rr.y, aa.y, variant), f);
        }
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
