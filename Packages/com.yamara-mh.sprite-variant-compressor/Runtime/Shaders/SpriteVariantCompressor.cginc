#ifndef SPRITE_VARIANT_COMPRESSOR_INCLUDED
#define SPRITE_VARIANT_COMPRESSOR_INCLUDED

// インデックス画像: RGB = パレット X (u), A = パレット Y (v)。0..1 を [0, G-1] に対応させる。
// パレット: 幅 G, 高さ G*K。バリアント k は y = k*G .. k*G+G-1 の行。中身は乗算済みアルファの RGBA (ガンマ空間)。
sampler2D _MainTex;
float4 _MainTex_TexelSize;
sampler2D _PaletteTex;
float4 _PaletteParams; // (G, K, 1/G, 1/(G*K))

#ifdef SVC_OVERLAY
// バリアント固有の装飾タイル。マップ (R8) の値 = アトラス内番号 + 1 (0 = なし)
sampler2D _OverlayAtlas;
float4 _OverlayAtlas_TexelSize;
sampler2D _OverlayMap;
float4 _OverlayMap_TexelSize;
float4 _OverlayParams; // (tilesX, tilesY, columns, tileSize)
#endif

inline half4 SVC_Lookup(float4 idx, float variant)
{
    float g = _PaletteParams.x;
    float u = idx.r * (g - 1.0);
    float v = idx.a * (g - 1.0);
    float2 puv = float2((u + 0.5) * _PaletteParams.z, (v + 0.5 + variant * g) * _PaletteParams.w);
    return tex2Dlod(_PaletteTex, float4(puv, 0, 0));
}

inline half4 SVC_FetchIndex(float2 texel)
{
    // インデックスはポイントサンプリング (インポート設定で Point)。テクセル中心を読む
    return tex2Dlod(_MainTex, float4((texel + 0.5) * _MainTex_TexelSize.xy, 0, 0));
}

// 1 テクセル分の色 (乗算済み, ガンマ空間)。装飾タイルがあればそちらを使う
inline half4 SVC_Texel(float2 texel, float variant)
{
    half4 c = SVC_Lookup(SVC_FetchIndex(texel), variant);
#ifdef SVC_OVERLAY
    float2 tc = clamp(texel, 0, _MainTex_TexelSize.zw - 1);
    float ts = _OverlayParams.w;
    float2 tile = floor((tc + 0.5) / ts);
    float2 muv = (tile + float2(0.5, 0.5 + variant * _OverlayParams.y)) * _OverlayMap_TexelSize.xy;
    float slot = floor(tex2Dlod(_OverlayMap, float4(muv, 0, 0)).r * 255.0 + 0.5) - 1.0;
    if (slot >= 0)
    {
        float cols = _OverlayParams.z;
        float cy = floor((slot + 0.5) / cols);
        float cx = slot - cy * cols;
        float2 at = float2(cx, cy) * ts + (tc - tile * ts) + 0.5;
        half4 o = tex2Dlod(_OverlayAtlas, float4(at * _OverlayAtlas_TexelSize.xy, 0, 0));
        c = half4(o.rgb * o.a, o.a);
    }
#endif
    return c;
}

// 4 テクセルそれぞれをパレットで色に変換してから補間する (座標を補間すると無関係な色が混ざるため)。
// 戻り値は乗算済みアルファ。プロジェクトがリニア色空間ならリニアに変換済み。
inline half4 SVC_Sample(float2 uv, float variant)
{
    float2 p = uv * _MainTex_TexelSize.zw - 0.5;
    float2 i0 = floor(p);
    float2 f = p - i0;

    half4 c00 = SVC_Texel(i0, variant);
    half4 c10 = SVC_Texel(i0 + float2(1, 0), variant);
    half4 c01 = SVC_Texel(i0 + float2(0, 1), variant);
    half4 c11 = SVC_Texel(i0 + float2(1, 1), variant);
    half4 c = lerp(lerp(c00, c10, f.x), lerp(c01, c11, f.x), f.y);

    c.a = saturate(c.a);
    c.rgb = clamp(c.rgb, 0, c.a);
    // 完全透明部に残るごく薄いアルファを除去
    c *= step(0.75 / 255.0, c.a);

#if !defined(UNITY_COLORSPACE_GAMMA)
    half3 straight = c.a > 0 ? c.rgb / c.a : 0;
    c.rgb = GammaToLinearSpace(straight) * c.a;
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
