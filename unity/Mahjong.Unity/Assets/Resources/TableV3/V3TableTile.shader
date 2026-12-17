Shader "Mahjong/V3TableTile"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0

        _SweepPeriod ("Sweep Period", Float) = 2.4
        _SweepActiveRatio ("Sweep Active Ratio", Float) = 0.50
        _SweepWidth ("Sweep Half Width", Float) = 0.28
        _SweepIntensity ("Sweep Peak Alpha", Float) = 0.92
        _SweepManualPhase ("Manual Sweep Phase (-1 = Auto)", Float) = -1.0
    }

    SubShader
    {
        Tags
        {
            "Queue"="Transparent"
            "IgnoreProjector"="True"
            "RenderType"="Transparent"
            "PreviewType"="Plane"
            "CanUseSpriteAtlas"="True"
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
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "Default"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 2.0

            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP

            struct appdata_t
            {
                float4 vertex   : POSITION;
                float4 color    : COLOR;
                float2 texcoord : TEXCOORD0;
                float2 uv1      : TEXCOORD1;
                float2 uv2      : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex        : SV_POSITION;
                fixed4 color         : COLOR;
                float2 texcoord      : TEXCOORD0;
                float2 uv1           : TEXCOORD1;
                float2 uv2           : TEXCOORD2;
                float4 worldPosition : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            fixed4 _Color;
            fixed4 _TextureSampleAdd;
            float4 _ClipRect;
            float4 _MainTex_ST;

            float _SweepPeriod;
            float _SweepActiveRatio;
            float _SweepWidth;
            float _SweepIntensity;
            float _SweepManualPhase;

            v2f vert(appdata_t v)
            {
                v2f OUT;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.worldPosition = v.vertex;
                OUT.vertex = UnityObjectToClipPos(OUT.worldPosition);
                OUT.texcoord = TRANSFORM_TEX(v.texcoord, _MainTex);
                OUT.uv1 = v.uv1;
                OUT.uv2 = v.uv2;
                OUT.color = v.color * _Color;
                return OUT;
            }

            fixed4 frag(v2f IN) : SV_Target
            {
                fixed4 color;
                if (IN.uv2.x >= 0.5)
                {
                    float activeRatio = clamp(_SweepActiveRatio, 0.05, 0.95);
                    float cycle = _SweepManualPhase >= 0.0
                        ? frac(_SweepManualPhase)
                        : frac(_Time.y / max(_SweepPeriod, 0.1));

                    float alpha = 0.0;
                    if (cycle <= activeRatio)
                    {
                        float t = cycle / activeRatio;
                        float sweepCenter = lerp(-0.45, 1.85, t);
                        float diag = IN.uv1.x * 0.72 + (1.0 - IN.uv1.y) * 0.68;
                        float dist = abs(diag - sweepCenter) / max(_SweepWidth, 0.02);
                        float band = exp(-dist * dist * 2.0) * smoothstep(1.35, 0.0, dist);
                        float edgeFade = smoothstep(0.0, 0.14, IN.uv1.x) *
                                         smoothstep(1.0, 0.86, IN.uv1.x) *
                                         smoothstep(0.0, 0.14, IN.uv1.y) *
                                         smoothstep(1.0, 0.86, IN.uv1.y);
                        float fadeEnds = smoothstep(0.0, 0.10, t) * smoothstep(1.0, 0.90, t);
                        alpha = saturate(band * edgeFade * fadeEnds * _SweepIntensity * IN.color.a);
                    }
                    color = fixed4(1.0, 1.0, 1.0, alpha);
                }
                else
                {
                    color = (tex2D(_MainTex, IN.texcoord) + _TextureSampleAdd) * IN.color;
                }

                #ifdef UNITY_UI_CLIP_RECT
                color.a *= UnityGet2DClipping(IN.worldPosition.xy, _ClipRect);
                #endif

                #ifdef UNITY_UI_ALPHACLIP
                clip(color.a - 0.001);
                #endif

                return color;
            }
            ENDCG
        }
    }
}
