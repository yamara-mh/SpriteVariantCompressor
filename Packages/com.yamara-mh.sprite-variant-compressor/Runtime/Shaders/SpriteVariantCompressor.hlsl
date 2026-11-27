#ifndef SPRITE_VARIANT_COMPRESSOR_INCLUDED
#define SPRITE_VARIANT_COMPRESSOR_INCLUDED

// URP 専用。SRP Batcher 対応のため、マテリアル値はすべて UnityPerMaterial に置き、
// どのセットでも同じシェーダーバリアント (キーワードなし) で描画する。
//
// インデックス画像: RGB = パレット X (u), A = パレット Y (v)。0..1 を [0, G-1] に対応させる。
// パレット: 幅 G, 高さ G*K。バリアント k は y = k*G .. k*G+G-1 の行。中身は乗算済みアルファの RGBA (ガンマ空間)。
// 差分タイル: マップ (R8) の値 = アトラス内番号 + 1 (0 = なし)。tilesX = 0 なら差分タイルなし。
// 線対称: 色違い k は段 2k (そのまま側) と 2k+1 (反転側)。反転側は _MirrorParams の範囲外のテクセルを透明にする。
// パレットを共通にしたときは、パレットは色違いの数だけ (差分タイルのマップは段ごと)
// (反転すると元画像の外にはみ出す部分や、対称線上の画素を描かないため)。

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

TEXTURE2D(_MainTex);        // インデックス (整数座標で Load)
TEXTURE2D(_IndexTex2);      // インデックスの 2 枚目 (単純な所。大きなブロックの形式)。行 _IndexParams.w から上
TEXTURE2D(_PaletteTex);     // パレット (バイリニア)
SAMPLER(sampler_PaletteTex);
TEXTURE2D(_OverlayAtlas);   // 差分タイル (Load)
TEXTURE2D(_OverlayMap);     // 差分タイルの割り当て (Load)

// レイアウトは全シェーダー・全パスで同一にすること (SRP Batcher の条件)
CBUFFER_START(UnityPerMaterial)
    float4 _IndexParams;    // (幅, 高さ, 1 = 補間しない (Point), 2 枚目が始まる行 (0 = 1 枚だけ))
    float4 _PaletteParams;  // (G, K, 1/G, 1/(G*K))
    float4 _OverlayParams;  // (tilesX, tilesY, columns, tileSize)。tilesX = 0 で無効
    float4 _MirrorParams;   // 線対称: (向き 1 = 縦の対称線 / 2 = 横, 反転側で描くテクセルの最小, 最大, 1 = パレット共通)。x = 0 で無効
    half4 _Color;
    float _Variant;         // バリアント番号 (SpriteRenderer はバリアント別マテリアル、uGUI は UV1 で加算)
CBUFFER_END

inline half4 SVC_Lookup(half4 idx, float variant)
{
    float g = _PaletteParams.x;
    // 線対称でパレット共通なら、段 2k と 2k+1 はパレット k を使う
    variant = _MirrorParams.w > 0.5 ? floor(variant * 0.5 + 0.25) : variant;
    float u = idx.r * (g - 1.0);
    float v = idx.a * (g - 1.0);
    float2 puv = float2((u + 0.5) * _PaletteParams.z, (v + 0.5 + variant * g) * _PaletteParams.w);
    return SAMPLE_TEXTURE2D_LOD(_PaletteTex, sampler_PaletteTex, puv, 0);
}

// 1 テクセル分の色 (乗算済み, ガンマ空間)。差分タイルがあればそちらを使う
inline half4 SVC_Texel(int2 t, float variant)
{
    t = clamp(t, int2(0, 0), int2(_IndexParams.xy) - 1);
    UNITY_BRANCH
    if (_MirrorParams.x > 0.5 && frac(variant * 0.5) > 0.25)
    {
        float a = _MirrorParams.x < 1.5 ? t.x : t.y;
        if (a < _MirrorParams.y || a > _MirrorParams.z) return half4(0, 0, 0, 0);
    }

    half4 idx;
    // 単純な所 (大きなブロックの形式) は 2 枚目。四角形ごとにどちらか一方なので、分岐はほぼそろう
    UNITY_BRANCH
    if (_IndexParams.w > 0.5 && t.y >= (int)_IndexParams.w)
        idx = LOAD_TEXTURE2D_LOD(_IndexTex2, t - int2(0, (int)_IndexParams.w), 0);
    else
        idx = LOAD_TEXTURE2D_LOD(_MainTex, t, 0);
    half4 c;
    // パレットを使わないセット (_PaletteParams.x = 0) はインデックスに色がそのまま入っている
    UNITY_BRANCH
    if (_PaletteParams.x < 0.5) c = half4(idx.rgb * idx.a, idx.a);
    else c = SVC_Lookup(idx, variant);

    // マテリアル定数による分岐なので全ピクセルで同じ側を通る (分岐コストはほぼない)
    UNITY_BRANCH
    if (_OverlayParams.x > 0.5)
    {
        uint ts = (uint)_OverlayParams.w;
        uint2 ut = (uint2)t;
        uint2 tile = ut / ts;
        uint2 m = uint2(tile.x, tile.y + (uint)variant * (uint)_OverlayParams.y);
        int slot = (int)(LOAD_TEXTURE2D_LOD(_OverlayMap, m, 0).r * 255.0 + 0.5) - 1;
        if (slot >= 0)
        {
            uint cols = (uint)_OverlayParams.z;
            uint2 cell = uint2((uint)slot % cols, (uint)slot / cols);
            half4 o = LOAD_TEXTURE2D_LOD(_OverlayAtlas, cell * ts + (ut - tile * ts), 0);
            c = half4(o.rgb * o.a, o.a);
        }
    }
    return c;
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
        float2 p = uv * _IndexParams.xy - 0.5;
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
