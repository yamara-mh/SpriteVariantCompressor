Shader "SpriteVariantCompressor/Sprite"
{
    // URP 専用 / SRP Batcher 対応。
    // セット (マテリアル) が違っても同じシェーダーバリアントなので、SetPass Call はまとまる。
    // 色違いは Renderer Shader User Value (SpriteRenderer.SetShaderUserValue) で選ぶ。
    // マテリアルはセットに 1 つで、SRP Batcher が効く。
    // _Variant は自前のマテリアルで色違いを固定したいとき用 (Renderer Shader User Value に足される)。
    Properties
    {
        [PerRendererData] _MainTex ("Index (RGB=X, A=Y)", 2D) = "black" {}
        [NoScaleOffset] _PaletteTex ("Palette", 2D) = "black" {}
        _IndexParams ("Index Size (w, h)", Vector) = (1, 1, 0, 0)
        _PaletteParams ("Palette Params (G, K, 1/width, 1/height)", Vector) = (32, 1, 0.03125, 0.03125)
        _MapParams ("Color Map Params (shared backgrounds)", Vector) = (0, 0, 0, 0)
        _Variant ("Variant", Float) = 0
        _Color ("Tint", Color) = (1,1,1,1)
    }

    // 1 つ目 (LOD 200): Gather でインデックスを読む版。使えない GPU (GLES 3.0 など) や Shader.maximumLOD < 200 では 2 つ目 (LOD 100、Load 4 回) を使う
    SubShader
    {
        LOD 200
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "False"
        }

        Cull Off
        ZWrite Off
        Blend One OneMinusSrcAlpha

        // LightMode 無し (SRPDefaultUnlit): 2D Renderer / Universal Renderer の両方で描画される
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            // 2D Animation の GPU スキニング用 (Unity が自動で設定)。それ以外のキーワードは持たない
            #pragma multi_compile _ SKINNED_SPRITE

            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"
            #include "SpriteVariantCompressor.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float2 mapUV : TEXCOORD1; // 似た画像の共有だけ: 色の変化の地図を読む位置
                UNITY_SKINNED_VERTEX_INPUTS
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float3 uv : TEXCOORD0;
                float2 mapUV : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                UNITY_SKINNED_VERTEX_COMPUTE(v);
                SetUpSpriteInstanceProperties();
                v.positionOS = UnityFlipSprite(v.positionOS, unity_SpriteProps.xy);
                o.positionCS = TransformObjectToHClip(v.positionOS);
                o.uv = float3(v.uv, 0);
                o.mapUV = v.mapUV;
                // 色違いごとのブロック: 描かない色違いの四角形は潰す
                if (!SVC_VariantVisible(o.uv, _Variant + (float)(unity_RendererUserValue & 0xFFFFu))) o.positionCS = float4(0, 0, 0, 0);
                o.color = v.color * _Color * unity_SpriteColor;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half4 c = SVC_Sample(i.uv, _Variant + (float)(unity_RendererUserValue & 0xFFFFu), i.mapUV);
                return SVC_Tint(c, i.color);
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
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "False"
        }

        Cull Off
        ZWrite Off
        Blend One OneMinusSrcAlpha

        // LightMode 無し (SRPDefaultUnlit): 2D Renderer / Universal Renderer の両方で描画される
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            // 2D Animation の GPU スキニング用 (Unity が自動で設定)。それ以外のキーワードは持たない
            #pragma multi_compile _ SKINNED_SPRITE

            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"
            #include "SpriteVariantCompressor.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float2 mapUV : TEXCOORD1; // 似た画像の共有だけ: 色の変化の地図を読む位置
                UNITY_SKINNED_VERTEX_INPUTS
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float3 uv : TEXCOORD0;
                float2 mapUV : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                UNITY_SKINNED_VERTEX_COMPUTE(v);
                SetUpSpriteInstanceProperties();
                v.positionOS = UnityFlipSprite(v.positionOS, unity_SpriteProps.xy);
                o.positionCS = TransformObjectToHClip(v.positionOS);
                o.uv = float3(v.uv, 0);
                o.mapUV = v.mapUV;
                // 色違いごとのブロック: 描かない色違いの四角形は潰す
                if (!SVC_VariantVisible(o.uv, _Variant + (float)(unity_RendererUserValue & 0xFFFFu))) o.positionCS = float4(0, 0, 0, 0);
                o.color = v.color * _Color * unity_SpriteColor;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half4 c = SVC_Sample(i.uv, _Variant + (float)(unity_RendererUserValue & 0xFFFFu), i.mapUV);
                return SVC_Tint(c, i.color);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
