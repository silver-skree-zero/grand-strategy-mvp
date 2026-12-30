// Adds soft dots into the world density texture. Run by HeatMapController, only when the data changes.
// Each dot is a quad: position = its centre in map uv, texcoord0 = corner (-1..1) and radius in degrees,
// color = how much it adds to each layer.
Shader "Hidden/RogueAI/HeatMapDots"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Blend One One

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "HeatMapCore.cginc"

            float _Softness;

            struct appdata { float4 vertex : POSITION; float3 corner : TEXCOORD0; float4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 local : TEXCOORD0; float3 weight : TEXCOORD1; };

            v2f vert(appdata v)
            {
                v2f o;
                float2 reach = v.corner.z * float2(HeatLongitudeStretch(v.vertex.y) / 360.0, 1.0 / 180.0);
                float2 uv = v.vertex.xy + v.corner.xy * reach;
                o.pos = float4(uv * 2.0 - 1.0, 0.5, 1.0);
                #if UNITY_UV_STARTS_AT_TOP
                o.pos.y = -o.pos.y;                 // drawing straight into a texture, so Unity does not flip it for us
                #endif
                o.local = v.corner.xy;
                o.weight = v.color.rgb;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                float r = length(i.local);
                clip(1.0 - r);
                return float4(i.weight.rg * HeatDot(r, _Softness), i.weight.b * HeatRing(r), 0.0);
            }
            ENDCG
        }
    }
}
