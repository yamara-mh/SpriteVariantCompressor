Shader "SpriteVariantCompressor/Sprite"
{
    Properties
    {
        [PerRendererData] _MainTex ("Index (RGB=X, A=Y)", 2D) = "black" {}
        _PaletteTex ("Palette", 2D) = "black" {}
        _PaletteParams ("Palette Params (G, K, 1/G, 1/(G*K))", Vector) = (32, 1, 0.03125, 0.03125)
        _OverlayAtlas ("Overlay Atlas", 2D) = "black" {}
        _OverlayMap ("Overlay Map", 2D) = "black" {}
        _OverlayParams ("Overlay Params (tilesX, tilesY, cols, tileSize)", Vector) = (1, 1, 1, 16)
        [PerRendererData] _Variant ("Variant", Float) = 0
        _Color ("Tint", Color) = (1,1,1,1)
        [HideInInspector] _RendererColor ("RendererColor", Color) = (1,1,1,1)
        [HideInInspector] _Flip ("Flip", Vector) = (1,1,1,1)
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "False"
        }

        Cull Off
        Lighting Off
        ZWrite Off
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma shader_feature_local _ SVC_OVERLAY
            #include "UnityCG.cginc"
            #include "SpriteVariantCompressor.cginc"

            fixed4 _Color;
            float _Variant;
            fixed4 _RendererColor;
            float2 _Flip;

            struct appdata
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 texcoord : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
                float2 texcoord : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float4 pos = v.vertex;
                pos.xy *= _Flip;
                o.vertex = UnityObjectToClipPos(pos);
                o.texcoord = v.texcoord;
                o.color = v.color * _Color * _RendererColor;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                half4 c = SVC_Sample(i.texcoord, _Variant);
                return SVC_Tint(c, i.color);
            }
            ENDCG
        }
    }

    Fallback Off
}
