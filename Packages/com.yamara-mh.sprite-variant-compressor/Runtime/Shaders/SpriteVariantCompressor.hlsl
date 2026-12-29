#ifndef SPRITE_VARIANT_COMPRESSOR_INCLUDED
#define SPRITE_VARIANT_COMPRESSOR_INCLUDED

// URP 専用。SRP Batcher 対応のため、マテリアル値はすべて UnityPerMaterial に置き、
// どのセットでも同じシェーダーバリアント (キーワードなし) で描画する。
//
// インデックス画像: RGB = パレット X (u), A = パレット Y (v)。0..1 を [0, G-1] に対応させる。
// パレット: 幅 G, 高さ G*K (圧縮したパレットは 1 段を S × S (S = G をブロックの倍数に広げた大きさ) にして、幅 S, 高さ S*K)。バリアント k は y = k*S .. k*S+G-1 の行。中身は乗算済みアルファの RGBA (ガンマ空間)。

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

TEXTURE2D(_MainTex);        // インデックス (整数座標で Load、または Gather。ポイント・クランプ)
SAMPLER(sampler_MainTex);
TEXTURE2D(_PaletteTex);     // パレット (バイリニア)
SAMPLER(sampler_PaletteTex);

// レイアウトは全シェーダー・全パスで同一にすること (SRP Batcher の条件)
CBUFFER_START(UnityPerMaterial)
    float4 _IndexParams;    // (幅, 高さ, 補間: 0 = バイリニア、1 = ポイント、2 + 倍率 = FSR 1 (EASU。1 画面画素あたりのテクセルが倍率以下の所), フラグ SVC_FLAG_*)
    float4 _PaletteParams;  // (G, K, 1/テクスチャの幅, 1/テクスチャの高さ)。圧縮したパレットは段ごとに広げてある (段の間隔 = 高さ / K)
    float4 _MapParams;      // カラーシフト (_PaletteParams.x < 0): (地図の点の数 − 1 (x, y), 白さの係数の地図までの高さ (0 = 無い), 地図の 1 枚分の高さ)
    half4 _Color;
    float _Variant;         // バリアント番号 (SpriteRenderer は Renderer Shader User Value、uGUI は UV1 を足す)
CBUFFER_END

#define SVC_FLAG_WIDE     4u  // 色違いが 20 枚より多い (頂点の色違いの印を、17 枚ずつの組に分けて持つ)

// 色違いごとのブロック: 頂点の UV の整数部に「この四角形を描く色違い」のビット (u: 0〜9 番、v: 10〜19 番) が入っている (0 = 全部)。
// u が負なら「FSR 1 を使わずバイリニアで描く四角形」(u = −1 − 元の u)。拡大率によらず四角形ごとに選べる (データは増えない)。
// uv.xy を元に戻し、uv.z に その印 (1 = バイリニア) を入れる。描かない色違いなら false
bool SVC_VariantVisible(inout float3 uvb, float variant)
{
    // カラーシフトの追加の色違い: ベースのセットの Sprite を使うので、基準の絵として描く区間だけを描く
    if (_PaletteParams.x < -0.5 && _PaletteParams.y < -0.5) variant = -1 - _PaletteParams.y;
    uvb.z = uvb.x < -0.5 ? 1 : 0;
    float2 uv = float2(uvb.z > 0.5 ? -1 - uvb.x : uvb.x, uvb.y);
    float2 hi = floor(uv * 0.5);
    uvb.xy = uv - hi * 2;
    uint mask = (uint)hi.x | ((uint)hi.y << 10);
    if (mask == 0) return true;
    uint v = (uint)(variant + 0.5);
    // 色違いが 20 枚より多いセット: 下の 17 ビット = 17 枚の組の中の色違い、上の 3 ビット = 何組目か
    if (((uint)_IndexParams.w & SVC_FLAG_WIDE) != 0u) return v / 17u == mask >> 17 && ((mask >> (v % 17u)) & 1u) != 0;
    return ((mask >> v) & 1u) != 0;
}

// _IndexParams.w のフラグ (マテリアルごとの定数なので分岐しても負荷はほぼ増えない)
#define SVC_FLAG_SNAP     1u  // パレットを読む位置を整数 (マスの中心) に丸める
#define SVC_FLAG_SCREEN   2u  // 画面全体が FSR 1 で拡大されるカメラでは、FSR 1 を使わずバイリニアで描く

// 描いているカメラの画面が、あとで FSR 1 で拡大されるなら 1 (Runtime/ScreenFsr.cs が入れる)
float _SVC_ScreenFsr;

// PC 向けの BC7 は、不透明な所のアルファが 254 になることがあり、暗い色では後ろの明るい色が透けて見える。これ以上なら不透明とみなす (253.5 / 255)
#define SVC_OPAQUE 0.9941

// uGUI の RectMask2D: 切り抜きの枠からの距離 (xy) と、1 にするまでの傾き (zw)。Softness が 0 なら、枠で 1 画素分だけなじむ (UI/Default と同じ計算)
float4 SVC_ClipMask(float2 positionOS, float clipW, float4 clipRect, float2 softness)
{
    float2 pixel = clipW / abs(mul((float2x2)UNITY_MATRIX_P, _ScreenParams.xy));
    float4 rect = clamp(clipRect, -2e10, 2e10);
    return float4(positionOS * 2 - rect.xy - rect.zw, 0.25 / (0.25 * softness + abs(pixel)));
}

half SVC_ClipAlpha(float4 mask, float4 clipRect)
{
    float2 m = saturate((clipRect.zw - clipRect.xy - abs(mask.xy)) * mask.zw);
    return m.x * m.y;
}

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

// ---- FSR 1 (EASU) の拡大 (_IndexParams.z = 2 + 倍率 で、1 画面画素あたりのテクセルが倍率以下の所だけ)
// AMD FidelityFX Super Resolution 1 の EASU (Edge Adaptive Spatial Upsampling) の考え方を、インデックスを色にしてから混ぜる形に書き直したもの。
// 元: https://github.com/GPUOpen-Effects/FidelityFX-FSR  MIT License, Copyright (c) 2021 Advanced Micro Devices, Inc.
// まわり 12 テクセルの明るさから境目の向き・強さを求め、境目に沿って伸ばした Lanczos 2 に近い重みで混ぜる。
// 結果は真ん中の 4 テクセルの最小〜最大に収める (リンギングが出ず、のりしろ 1 テクセルの外の色がその範囲を超えて混ざらない)。
// ビルド側の同じ計算: Editor/Easu.cs
//     b c
//   e f g h
//   i j k l
//     n o
static const int2 SVC_EasuTap[12] = { int2(0, -1), int2(1, -1), int2(-1, 0), int2(0, 0), int2(1, 0), int2(2, 0),
                                     int2(-1, 1), int2(0, 1), int2(1, 1), int2(2, 1), int2(0, 2), int2(1, 2) };

void SVC_EasuSet(inout float2 dir, inout float len, float w, float lA, float lB, float lC, float lD, float lE)
{
    float dc = lD - lC, cb = lC - lB, dx = lD - lB;
    float lx = saturate(abs(dx) / max(max(abs(dc), abs(cb)), 1e-8));
    float ec = lE - lC, ca = lC - lA, dy = lE - lA;
    float ly = saturate(abs(dy) / max(max(abs(ec), abs(ca)), 1e-8));
    dir += float2(dx, dy) * w;
    len += (lx * lx + ly * ly) * w;
}

half4 SVC_Easu(int2 i0, float2 f, float variant)
{
    int2 mx = int2(_IndexParams.xy) - 1;
    bool plain = _PaletteParams.x < 0.5;
    half4 idx[12];
    [unroll] for (int t0 = 0; t0 < 12; t0++) idx[t0] = LOAD_TEXTURE2D_LOD(_MainTex, clamp(i0 + SVC_EasuTap[t0], 0, mx), 0);
    bool same = true;
    [unroll] for (int t1 = 0; t1 < 12; t1++) same = same && all(idx[t1] == idx[3]);

    half4 res;
    // 12 テクセルとも同じ値 (ベタ塗りの所) なら 1 回だけ読む
    UNITY_BRANCH
    if (same)
    {
        res = plain ? half4(idx[3].rgb * idx[3].a, idx[3].a) : SVC_Lookup(idx[3], variant);
    }
    else
    {
        float4 c[12];
        float l[12];
        [unroll] for (int t2 = 0; t2 < 12; t2++)
        {
            c[t2] = plain ? float4(idx[t2].rgb * idx[t2].a, idx[t2].a) : (float4)SVC_Lookup(idx[t2], variant);
            l[t2] = 0.5 * c[t2].r + c[t2].g + 0.5 * c[t2].b;
        }

        float2 dir = 0;
        float len = 0;
        SVC_EasuSet(dir, len, (1 - f.x) * (1 - f.y), l[0], l[2], l[3], l[4], l[7]);
        SVC_EasuSet(dir, len, f.x * (1 - f.y), l[1], l[3], l[4], l[5], l[8]);
        SVC_EasuSet(dir, len, (1 - f.x) * f.y, l[3], l[6], l[7], l[8], l[10]);
        SVC_EasuSet(dir, len, f.x * f.y, l[4], l[7], l[8], l[9], l[11]);

        float dr = dot(dir, dir);
        dir = dr < 1.0 / 32768.0 ? float2(1, 0) : dir * rsqrt(max(dr, 1e-12));
        len *= 0.5;
        len *= len;
        float stretch = dot(dir, dir) / max(abs(dir.x), abs(dir.y));
        float2 len2 = float2(1 + (stretch - 1) * len, 1 - 0.5 * len);
        float lob = 0.5 + ((1.0 / 4.0 - 0.04) - 0.5) * len;
        float clp = 1.0 / lob;

        float4 acc = 0;
        float aw = 0;
        [unroll] for (int t3 = 0; t3 < 12; t3++)
        {
            float2 off = float2(SVC_EasuTap[t3]) - f;
            float2 v = float2(dot(off, dir), dot(off, float2(-dir.y, dir.x))) * len2;
            float d2 = min(dot(v, v), clp);
            float wB = 2.0 / 5.0 * d2 - 1, wA = lob * d2 - 1;
            wB *= wB;
            wA *= wA;
            float w = (25.0 / 16.0 * wB - (25.0 / 16.0 - 1.0)) * wA;
            acc += c[t3] * w;
            aw += w;
        }

        float4 mn = min(min(c[3], c[4]), min(c[7], c[8]));
        float4 mxc = max(max(c[3], c[4]), max(c[7], c[8]));
        res = (half4)clamp(acc / aw, mn, mxc);
    }

    return res;
}

inline half4 SVC_Bilerp(half4 c00, half4 c10, half4 c01, half4 c11, float2 f)
{
    return lerp(lerp(c00, c10, f.x), lerp(c01, c11, f.x), f.y);
}

// カラーシフト (_PaletteParams = (-1 (不透明な絵) か -2 (透明な所のある絵), 基準の絵の番号 (追加の色違いは -1 - 番号), 1 / 地図の幅, 1 / 地図の高さ)): 基準の絵の色を、カラーシフト区画でこの絵の色に変える。
// 地図は RGB = ずれ、A = 倍率で、縦に基準以外の絵が並ぶ。色 = 色 + ずれ + 倍率 × (色 − 0.5)。
// 白さの係数の地図があれば、色 + ずれ + 倍率 × (色 − 1) + 係数 × (R・G・B の最小 − 1) (白い柄を残して地の色相だけを変える絵)。
// その A は中間の明るさで、4 × 明るさ × (1 − 明るさ) を掛けて足す (黒と白を保ったまま明暗の付き方を変える)。
// mapUV = 絵の中の位置 (0〜1。頂点の UV1)。アトラスの中の位置とは別なので、ブロックの共有・縮小記録・拡大記録と一緒に使える。専用のブロックは負で、そのまま描く。
// ビルド側の同じ計算: Editor/SpriteVariantBuilder.Shared.cs の SharedMap
inline half3 SVC_SharedColor(half3 c, float2 mapUV, float variant)
{
    float base = _PaletteParams.y;
    // 追加の色違い: 基準の絵はベースのセットにあるので、どの色違いにも地図を当てる
    bool addOn = base < -0.5;
    if (mapUV.x < -0.5 || !addOn && abs(variant - base) < 0.5) return c;
    float row = !addOn && variant > base ? variant - 1 : variant;
    float2 pos = saturate(mapUV) * _MapParams.xy + 0.5 + float2(0, row * _MapParams.w);
    float4 m = SAMPLE_TEXTURE2D_LOD(_PaletteTex, sampler_PaletteTex, pos * _PaletteParams.zw, 0) * (255.0 / 127.0) - 128.0 / 127.0;
    bool white = _MapParams.z > 0.5;
    float3 o = c + m.rgb + 2.0 * m.a * (c - (white ? 1.0 : 0.5));
    UNITY_BRANCH
    if (white)
    {
        float4 u = SAMPLE_TEXTURE2D_LOD(_PaletteTex, sampler_PaletteTex, (pos + float2(0, _MapParams.z)) * _PaletteParams.zw, 0) * (255.0 / 127.0) - 128.0 / 127.0;
        float l = dot(c, float3(0.299, 0.587, 0.114));
        o += 2.0 * u.rgb * (min(c.r, min(c.g, c.b)) - 1.0) + u.a * 4.0 * l * (1.0 - l);
    }

    return (half3)saturate(o);
}

// 4 テクセルそれぞれをパレットで色に変換してから補間する (座標を補間すると無関係な色が混ざるため)。
// 戻り値は乗算済みアルファ。プロジェクトがリニア色空間ならリニアに変換済み。
inline half4 SVC_Sample(float3 uvb, float variant, float2 mapUV)
{
    float2 uv = uvb.xy;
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
    else if (_IndexParams.z > 1.5 && max(fw.x, fw.y) <= _IndexParams.z - 2.0 + 0.001 && uvb.z < 0.5
             && !((flags & SVC_FLAG_SCREEN) != 0u && _SVC_ScreenFsr > 0.5))
    {
        // FSR 1 (EASU): 1 画面画素あたりのテクセルが「FSR 1 を使う倍率」以下で、バイリニアで描く印の無い四角形だけ
        c = SVC_Easu(i0, f, variant);
    }
    else if (_PaletteParams.x < 0.5)
    {
        // パレットを使わないセットは、GPU のバイリニアで 1 回読めば足りる。4 テクセルとも不透明 (混ぜた不透明度が 1) か、
        // どれも透明 (0) なら、乗算済みにしてから混ぜるのと同じ色になる。半透明が混じる輪郭だけ、1 テクセルずつ読んで混ぜる
        c = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_LinearClamp, uv, 0);
        if (c.a >= SVC_OPAQUE) c.a = 1;
        UNITY_BRANCH
        if (c.a < 1 && c.a > 0)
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

    // ほぼ不透明なら不透明に戻す (c は乗算済みなので、色も同じ倍率で戻す)
    if (c.a >= SVC_OPAQUE) c = half4(c.rgb / c.a, 1);

    // カラーシフト。地図は乗算前の色に当てる
    UNITY_BRANCH
    if (_PaletteParams.x < -0.5)
    {
        // 不透明な絵 (-1) では、アルファは必ず 1 にする
        half a = _PaletteParams.x < -1.5 ? c.a : 1;
        c = half4(SVC_SharedColor(c.rgb / max(c.a, 1.0 / 255.0), mapUV, variant) * a, a);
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
