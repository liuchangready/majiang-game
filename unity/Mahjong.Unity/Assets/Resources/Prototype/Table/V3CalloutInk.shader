Shader "Mahjong/UI/V3CalloutInk"
{
    Properties
    {
        [PerRendererData] _MainTex ("Declaration atlas", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };
            v2f vert(appdata_base v, half4 color : COLOR)
            {
                v2f o;
                o.vertex=UnityObjectToClipPos(v.vertex);
                o.uv=v.texcoord.xy;
                o.color=color;
                return o;
            }
            half4 frag(v2f i) : SV_Target
            {
                half4 ink=tex2D(_MainTex,i.uv);
                // The sheet's solid strokes have alpha around 253/255. Restore opacity
                // before fading the whole word, preserving antialiasing at the edges.
                ink.a=saturate((ink.a-.015h)/.95h);
                return ink*i.color;
            }
            ENDCG
        }
    }
}
