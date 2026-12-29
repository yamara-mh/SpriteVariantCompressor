Shader "SpriteVariantCompressor/UI"
{
    // uGUI 用 (URP)。uGUI は SRP Batcher を通らず Canvas 独自のバッチングで描画される。
    // バリアント番号は頂点の UV1.x (SpriteVariantImage が書き込む) で渡すので、
    // 同じセットなら色違いが混在しても 1 バッチになる。
    Properties
    {
        [PerRendererData] _MainTex ("Index (RGB=X, A=Y)", 2D) = "black" {}
        [NoScaleOffset] _PaletteTex ("Palette", 2D) = "black" {}
        _IndexParams ("Index Size (w, h)", Vector) = (1, 1, 0, 0)
        _PaletteParams ("Palette Params (G, K, 1/width, 1/height)", Vector) = (32, 1, 0.03125, 0.03125)
        _MapParams ("Color Map Params (shared backgrounds)", Vector) = (0, 0, 0, 0)
        _Variant ("Base Variant", Float) = 0
        _Color ("Tint", Color) = (1,1,1,1)

        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15

        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0
    }

    // 1 つ目 (LOD 200): Gather でインデックスを読む版。使えない GPU (GLES 3.0 など) や Shader.maximumLOD < 200 では 2 つ目 (LOD 100、Load 4 回) を使う
    SubShader
    {
        LOD 200
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "False"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "Default"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP

            #include "SpriteVariantCompressor.hlsl"

            float4 _ClipRect;
            float _UIMaskSoftnessX, _UIMaskSoftnessY; // RectMask2D の Softness

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float4 uv1 : TEXCOORD1; // x = バリアント番号、yz = カラーシフト区画を読む位置 (カラーシフトだけ)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float3 uv : TEXCOORD0;
                float4 mask : TEXCOORD1; // RectMask2D の切り抜き (SVC_ClipMask)
                nointerpolation float variant : TEXCOORD2;
                float2 mapUV : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.mask = SVC_ClipMask(v.positionOS.xy, o.positionCS.w, _ClipRect, float2(_UIMaskSoftnessX, _UIMaskSoftnessY));
                o.uv = float3(v.uv, 0);
                o.mapUV = v.uv1.yz;
                o.color = v.color * _Color;
                o.variant = _Variant + floor(v.uv1.x + 0.5);
                // 色違いごとのブロック: 描かない色違いの四角形は潰す
                if (!SVC_VariantVisible(o.uv, o.variant)) o.positionCS = float4(0, 0, 0, 0);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half4 c = SVC_Sample(i.uv, i.variant, i.mapUV);
                c = SVC_Tint(c, i.color);

                #ifdef UNITY_UI_CLIP_RECT
                c *= SVC_ClipAlpha(i.mask, _ClipRect);
                #endif

                #ifdef UNITY_UI_ALPHACLIP
                clip(c.a - 0.001);
                #endif

                return c;
            }
            ENDHLSL
        }
    }

    SubShader
    {
        LOD 100
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "False"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "Default"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP

            #include "SpriteVariantCompressor.hlsl"

            float4 _ClipRect;
            float _UIMaskSoftnessX, _UIMaskSoftnessY; // RectMask2D の Softness

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float4 uv1 : TEXCOORD1; // x = バリアント番号、yz = カラーシフト区画を読む位置 (カラーシフトだけ)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float3 uv : TEXCOORD0;
                float4 mask : TEXCOORD1; // RectMask2D の切り抜き (SVC_ClipMask)
                nointerpolation float variant : TEXCOORD2;
                float2 mapUV : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.mask = SVC_ClipMask(v.positionOS.xy, o.positionCS.w, _ClipRect, float2(_UIMaskSoftnessX, _UIMaskSoftnessY));
                o.uv = float3(v.uv, 0);
                o.mapUV = v.uv1.yz;
                o.color = v.color * _Color;
                o.variant = _Variant + floor(v.uv1.x + 0.5);
                // 色違いごとのブロック: 描かない色違いの四角形は潰す
                if (!SVC_VariantVisible(o.uv, o.variant)) o.positionCS = float4(0, 0, 0, 0);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half4 c = SVC_Sample(i.uv, i.variant, i.mapUV);
                c = SVC_Tint(c, i.color);

                #ifdef UNITY_UI_CLIP_RECT
                c *= SVC_ClipAlpha(i.mask, _ClipRect);
                #endif

                #ifdef UNITY_UI_ALPHACLIP
                clip(c.a - 0.001);
                #endif

                return c;
            }
            ENDHLSL
        }
    }

    Fallback Off
}
